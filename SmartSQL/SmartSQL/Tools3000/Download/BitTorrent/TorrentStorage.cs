using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace SmartSqlTools.Tools3000.Download.BitTorrent
{
    /// <summary>
    /// 种子落盘：单文件使用 .part 临时文件，多文件按种子目录结构写入。
    /// 写入前会把已有数据按 piece 校验，天然支持断点续传。
    /// </summary>
    public sealed class TorrentStorage : IDisposable
    {
        private readonly TorrentMetadata _metadata;
        private readonly string _targetPath;
        private readonly string _partPath;
        private readonly string _rootPath;
        private readonly Dictionary<string, FileStream> _streams = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
        private readonly object _sync = new object();

        public TorrentStorage(TorrentMetadata metadata, string savePath)
        {
            _metadata = metadata;
            if (metadata.IsMultiFile)
            {
                var parent = Path.GetDirectoryName(savePath);
                if (string.IsNullOrWhiteSpace(parent))
                {
                    parent = Directory.GetCurrentDirectory();
                }
                _rootPath = Path.Combine(parent, Sanitize(metadata.Name));
            }
            else
            {
                _targetPath = savePath;
                _partPath = savePath + ".part";
                _rootPath = Path.GetDirectoryName(savePath) ?? Directory.GetCurrentDirectory();
            }
            if (!Directory.Exists(_rootPath))
            {
                Directory.CreateDirectory(_rootPath);
            }
        }

        public string ResultPath => _metadata.IsMultiFile ? _rootPath : _targetPath;

        /// <summary>
        /// 校验已存在的数据，返回每个 piece 是否已完成。
        /// </summary>
        public bool[] VerifyExisting(Action<int> progress)
        {
            var done = new bool[_metadata.PieceCount];
            string singlePath = null;
            if (!_metadata.IsMultiFile)
            {
                if (File.Exists(_partPath))
                {
                    singlePath = _partPath;
                }
                else if (File.Exists(_targetPath))
                {
                    singlePath = _targetPath;
                }
                if (singlePath == null)
                {
                    return done;
                }
            }

            var pieceLength = (int)_metadata.PieceLength;
            var buffer = new byte[pieceLength];
            using (var sha = SHA1.Create())
            {
                for (var index = 0; index < _metadata.PieceCount; index++)
                {
                    var offset = (long)index * _metadata.PieceLength;
                    var size = (int)_metadata.GetPieceSize(index);
                    if (!ReadAt(singlePath, offset, buffer, size))
                    {
                        continue;
                    }
                    sha.Initialize();
                    var hash = sha.ComputeHash(buffer, 0, size);
                    if (TorrentMetadata.HashEquals(hash, _metadata.PieceHashes[index]))
                    {
                        done[index] = true;
                        progress?.Invoke(size);
                    }
                }
            }
            return done;
        }

        private bool ReadAt(string singlePath, long offset, byte[] buffer, int count)
        {
            if (singlePath != null)
            {
                if (!File.Exists(singlePath) || new FileInfo(singlePath).Length < offset + count)
                {
                    return false;
                }
                using (var stream = new FileStream(singlePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    stream.Position = offset;
                    var read = 0;
                    while (read < count)
                    {
                        var current = stream.Read(buffer, read, count - read);
                        if (current <= 0)
                        {
                            return false;
                        }
                        read += current;
                    }
                }
                return true;
            }

            var position = offset;
            var remaining = count;
            var consumed = 0;
            foreach (var file in _metadata.Files)
            {
                if (remaining <= 0)
                {
                    break;
                }
                if (position >= file.Offset + file.Length)
                {
                    continue;
                }
                var local = position - file.Offset;
                var take = (int)Math.Min(remaining, file.Length - local);
                var path = GetFilePath(file);
                if (!File.Exists(path) || new FileInfo(path).Length < local + take)
                {
                    return false;
                }
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    stream.Position = local;
                    var read = 0;
                    while (read < take)
                    {
                        var current = stream.Read(buffer, consumed + read, take - read);
                        if (current <= 0)
                        {
                            return false;
                        }
                        read += current;
                    }
                }
                position += take;
                consumed += take;
                remaining -= take;
            }
            return remaining == 0;
        }

        public void WritePiece(int index, byte[] data)
        {
            var offset = (long)index * _metadata.PieceLength;
            if (!_metadata.IsMultiFile)
            {
                lock (_sync)
                {
                    using (var stream = new FileStream(_partPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
                    {
                        stream.Position = offset;
                        stream.Write(data, 0, data.Length);
                    }
                }
                return;
            }

            var position = offset;
            var consumed = 0;
            foreach (var file in _metadata.Files)
            {
                if (consumed >= data.Length)
                {
                    break;
                }
                if (position >= file.Offset + file.Length)
                {
                    continue;
                }
                var local = position - file.Offset;
                var take = (int)Math.Min(data.Length - consumed, file.Length - local);
                var stream = GetWriteStream(file);
                lock (_sync)
                {
                    stream.Position = local;
                    stream.Write(data, consumed, take);
                    stream.Flush();
                }
                position += take;
                consumed += take;
            }
        }

        private FileStream GetWriteStream(TorrentFile file)
        {
            var path = GetFilePath(file);
            FileStream stream;
            if (_streams.TryGetValue(path, out stream))
            {
                return stream;
            }
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }
            stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            _streams[path] = stream;
            return stream;
        }

        private string GetFilePath(TorrentFile file)
        {
            var full = Path.GetFullPath(Path.Combine(_rootPath, file.Path));
            var root = Path.GetFullPath(_rootPath);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("种子文件路径越界：" + file.Path);
            }
            return full;
        }

        public void Complete()
        {
            CloseStreams();
            if (_metadata.IsMultiFile)
            {
                return;
            }
            if (File.Exists(_targetPath))
            {
                File.Delete(_targetPath);
            }
            File.Move(_partPath, _targetPath);
        }

        private void CloseStreams()
        {
            lock (_sync)
            {
                foreach (var stream in _streams.Values)
                {
                    try
                    {
                        stream.Flush();
                        stream.Dispose();
                    }
                    catch
                    {
                    }
                }
                _streams.Clear();
            }
        }

        private static string Sanitize(string name)
        {
            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }
            return string.IsNullOrWhiteSpace(name) ? "torrent" : name;
        }

        public void Dispose()
        {
            CloseStreams();
        }
    }
}
