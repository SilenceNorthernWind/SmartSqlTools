using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 剪贴板图片、文件与多显示器布局的协议辅助方法。
    /// </summary>
    public static class RemoteTransfer
    {
        public sealed class IncomingFile
        {
            public string Path;
            public long Length;
            public FileStream Stream;
            public long Written;
        }

        public sealed class FileReceiver : IDisposable
        {
            private readonly string _folder;
            private readonly Dictionary<int, IncomingFile> _files = new Dictionary<int, IncomingFile>();
            private readonly object _sync = new object();

            public event EventHandler<string> FileReceived;

            public FileReceiver(string folder)
            {
                _folder = folder;
                if (!Directory.Exists(_folder))
                {
                    Directory.CreateDirectory(_folder);
                }
            }

            public void Offer(int id, string name, long length)
            {
                lock (_sync)
                {
                    Close(id);
                    try
                    {
                        var relative = SanitizeRelative(name);
                        var path = Path.Combine(_folder, relative);
                        var folder = Path.GetDirectoryName(path);
                        if (!string.IsNullOrEmpty(folder))
                        {
                            Directory.CreateDirectory(folder);
                        }
                        path = MakeUniquePath(path);
                        _files[id] = new IncomingFile
                        {
                            Path = path,
                            Length = length,
                            Stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)
                        };
                    }
                    catch
                    {
                        _files.Remove(id);
                    }
                }
            }

            public void Chunk(int id, long offset, byte[] data)
            {
                lock (_sync)
                {
                    IncomingFile file;
                    if (!_files.TryGetValue(id, out file))
                    {
                        return;
                    }
                    try
                    {
                        if (file.Stream.Position != offset)
                        {
                            file.Stream.Position = offset;
                        }
                        file.Stream.Write(data, 0, data.Length);
                        file.Written += data.Length;
                    }
                    catch
                    {
                        Close(id);
                    }
                }
            }

            public void Done(int id)
            {
                string path = null;
                lock (_sync)
                {
                    IncomingFile file;
                    if (_files.TryGetValue(id, out file))
                    {
                        try
                        {
                            file.Stream.Dispose();
                            path = file.Path;
                        }
                        catch
                        {
                        }
                        _files.Remove(id);
                    }
                }
                if (path != null)
                {
                    FileReceived?.Invoke(this, path);
                }
            }

            private static string MakeUniquePath(string path)
            {
                if (!File.Exists(path))
                {
                    return path;
                }
                var folder = Path.GetDirectoryName(path);
                var name = Path.GetFileNameWithoutExtension(path);
                var extension = Path.GetExtension(path);
                for (var i = 1; i < 1000; i++)
                {
                    var candidate = Path.Combine(folder, name + "(" + i + ")" + extension);
                    if (!File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                return path;
            }

            /// <summary>
            /// 接收端只允许落在接收目录内，逐段清理文件名，丢弃 .. 与非法字符，最多保留 8 层。
            /// </summary>
            private static string SanitizeRelative(string name)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    return "接收文件";
                }
                var parts = name.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                var safe = new List<string>();
                foreach (var part in parts)
                {
                    if (part == "." || part == ".." ||
                        part.IndexOf(':') >= 0)
                    {
                        continue;
                    }
                    var cleaned = Sanitize(part).Trim();
                    if (cleaned.Length == 0)
                    {
                        continue;
                    }
                    safe.Add(cleaned);
                }
                if (safe.Count == 0)
                {
                    return "接收文件";
                }
                if (safe.Count > 8)
                {
                    safe = safe.GetRange(safe.Count - 8, 8);
                }
                return string.Join(Path.DirectorySeparatorChar.ToString(), safe);
            }

            private void Close(int id)
            {
                IncomingFile file;
                if (_files.TryGetValue(id, out file))
                {
                    try
                    {
                        file.Stream.Dispose();
                    }
                    catch
                    {
                    }
                    _files.Remove(id);
                }
            }

            public void Dispose()
            {
                lock (_sync)
                {
                    foreach (var file in _files.Values)
                    {
                        try
                        {
                            file.Stream.Dispose();
                        }
                        catch
                        {
                        }
                    }
                    _files.Clear();
                }
            }

            private static string Sanitize(string name)
            {
                foreach (var invalid in Path.GetInvalidFileNameChars())
                {
                    name = name.Replace(invalid, '_');
                }
                return name;
            }
        }

        public sealed class SendProgress
        {
            public string Name { get; set; }
            public long Sent { get; set; }
            public long Total { get; set; }
            public int FileIndex { get; set; }
            public int FileCount { get; set; }
        }

        private sealed class TransferItem
        {
            public string FullPath;
            public string RelativeName;
            public long Length;
        }

        private static int _transferSeed = Environment.TickCount;

        public static byte[] BuildOffer(int id, string name, long length)
        {
            var nameBytes = Encoding.UTF8.GetBytes(NormalizeRelativeName(name));
            var payload = new byte[4 + 4 + nameBytes.Length + 8];
            WriteInt(payload, 0, id);
            WriteInt(payload, 4, nameBytes.Length);
            Buffer.BlockCopy(nameBytes, 0, payload, 8, nameBytes.Length);
            WriteLong(payload, 8 + nameBytes.Length, length);
            return payload;
        }

        public static bool TryParseOffer(byte[] payload, out int id, out string name, out long length)
        {
            id = 0;
            name = null;
            length = 0;
            if (payload == null || payload.Length < 16)
            {
                return false;
            }
            id = ReadInt(payload, 0);
            var nameLength = ReadInt(payload, 4);
            if (nameLength <= 0 || 8 + nameLength + 8 > payload.Length)
            {
                return false;
            }
            name = Encoding.UTF8.GetString(payload, 8, nameLength);
            length = ReadLong(payload, 8 + nameLength);
            return true;
        }

        public static byte[] BuildChunk(int id, long offset, byte[] data)
        {
            var payload = new byte[4 + 8 + data.Length];
            WriteInt(payload, 0, id);
            WriteLong(payload, 4, offset);
            Buffer.BlockCopy(data, 0, payload, 12, data.Length);
            return payload;
        }

        public static bool TryParseChunk(byte[] payload, out int id, out long offset, out byte[] data)
        {
            id = 0;
            offset = 0;
            data = null;
            if (payload == null || payload.Length < 12)
            {
                return false;
            }
            id = ReadInt(payload, 0);
            offset = ReadLong(payload, 4);
            data = new byte[payload.Length - 12];
            Buffer.BlockCopy(payload, 12, data, 0, data.Length);
            return true;
        }

        public static byte[] BuildId(int id)
        {
            var payload = new byte[4];
            WriteInt(payload, 0, id);
            return payload;
        }

        public static int ParseId(byte[] payload)
        {
            return payload != null && payload.Length >= 4 ? ReadInt(payload, 0) : -1;
        }

        public static void SendFiles(IEnumerable<string> paths, Action<byte, byte[]> send)
        {
            SendFiles(paths, send, null);
        }

        /// <summary>
        /// 发送文件或整个文件夹（保留相对目录结构），并按 4MiB 粒度回报进度。
        /// 接收端会逐段清理路径，不能越出接收目录。
        /// </summary>
        public static void SendFiles(IEnumerable<string> paths, Action<byte, byte[]> send, Action<SendProgress> progress)
        {
            var items = new List<TransferItem>();
            if (paths != null)
            {
                foreach (var path in paths)
                {
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }
                    try
                    {
                        if (File.Exists(path))
                        {
                            items.Add(new TransferItem
                            {
                                FullPath = path,
                                RelativeName = Path.GetFileName(path),
                                Length = new FileInfo(path).Length
                            });
                        }
                        else if (Directory.Exists(path))
                        {
                            CollectDirectory(path, items);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            if (items.Count == 0)
            {
                return;
            }

            var total = items.Sum(i => i.Length);
            long sent = 0;
            var id = Interlocked.Increment(ref _transferSeed) & 0x7FFFFFFF;
            if (id <= 0)
            {
                id = 1;
            }
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                Report(progress, item.RelativeName, sent, total, index + 1, items.Count);
                send(RemoteProtocol.TypeFileOffer, BuildOffer(id, item.RelativeName, item.Length));
                long offset = 0;
                long lastReport = 0;
                try
                {
                    using (var stream = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        var buffer = new byte[64 * 1024];
                        while (true)
                        {
                            var read = stream.Read(buffer, 0, buffer.Length);
                            if (read <= 0)
                            {
                                break;
                            }
                            var chunk = new byte[read];
                            Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                            send(RemoteProtocol.TypeFileChunk, BuildChunk(id, offset, chunk));
                            offset += read;
                            if (offset - lastReport >= 4 * 1024 * 1024)
                            {
                                lastReport = offset;
                                Report(progress, item.RelativeName, sent + offset, total, index + 1, items.Count);
                            }
                        }
                    }
                }
                catch
                {
                    // 单个文件读取失败不阻塞后续文件；接收端会保留不完整文件，由用户自行删除。
                }
                send(RemoteProtocol.TypeFileDone, BuildId(id));
                sent += item.Length;
                id++;
            }
            Report(progress, "完成", total, total, items.Count, items.Count);
        }

        private static void Report(Action<SendProgress> progress, string name, long sent, long total,
            int fileIndex, int fileCount)
        {
            if (progress == null)
            {
                return;
            }
            try
            {
                progress(new SendProgress
                {
                    Name = name,
                    Sent = sent,
                    Total = total,
                    FileIndex = fileIndex,
                    FileCount = fileCount
                });
            }
            catch
            {
            }
        }

        private static void CollectDirectory(string path, List<TransferItem> items)
        {
            var root = new DirectoryInfo(path);
            var prefix = root.Name;
            if (string.IsNullOrWhiteSpace(prefix))
            {
                var full = root.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                prefix = full.Length >= 2 && full[1] == ':'
                    ? full.Substring(0, 1) + "_drive"
                    : "文件夹";
            }
            var stack = new Stack<KeyValuePair<DirectoryInfo, string>>();
            stack.Push(new KeyValuePair<DirectoryInfo, string>(root, prefix));
            while (stack.Count > 0 && items.Count < 20000)
            {
                var pair = stack.Pop();
                FileInfo[] files;
                try
                {
                    files = pair.Key.GetFiles();
                }
                catch
                {
                    continue;
                }
                foreach (var file in files)
                {
                    try
                    {
                        if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }
                        items.Add(new TransferItem
                        {
                            FullPath = file.FullName,
                            RelativeName = pair.Value + "/" + file.Name,
                            Length = file.Length
                        });
                    }
                    catch
                    {
                    }
                }
                DirectoryInfo[] children;
                try
                {
                    children = pair.Key.GetDirectories();
                }
                catch
                {
                    continue;
                }
                foreach (var child in children)
                {
                    try
                    {
                        if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }
                        stack.Push(new KeyValuePair<DirectoryInfo, string>(
                            child, pair.Value + "/" + child.Name));
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static string NormalizeRelativeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "接收文件";
            }
            var normalized = name.Replace('\\', '/').TrimStart('/');
            if (normalized.Length > 1024)
            {
                normalized = normalized.Substring(normalized.Length - 1024);
            }
            return normalized;
        }

        public static byte[] EncodeImage(BitmapSource source)
        {
            if (source == null)
            {
                return null;
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var stream = new MemoryStream())
            {
                encoder.Save(stream);
                return stream.ToArray();
            }
        }

        public static BitmapSource DecodeImage(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return null;
            }
            var image = new BitmapImage();
            using (var stream = new MemoryStream(data))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
                image.StreamSource = stream;
                image.EndInit();
            }
            image.Freeze();
            return image;
        }

        public static byte[] BuildMonitorLayout(IEnumerable<Rectangle> monitors)
        {
            var list = new List<Rectangle>(monitors);
            var payload = new byte[4 + list.Count * 16];
            WriteInt(payload, 0, list.Count);
            for (var i = 0; i < list.Count; i++)
            {
                WriteInt(payload, 4 + i * 16, list[i].Left);
                WriteInt(payload, 8 + i * 16, list[i].Top);
                WriteInt(payload, 12 + i * 16, list[i].Width);
                WriteInt(payload, 16 + i * 16, list[i].Height);
            }
            return payload;
        }

        public static List<Rectangle> ParseMonitorLayout(byte[] payload)
        {
            var result = new List<Rectangle>();
            if (payload == null || payload.Length < 4)
            {
                return result;
            }
            var count = ReadInt(payload, 0);
            for (var i = 0; i < count && 4 + i * 16 + 16 <= payload.Length; i++)
            {
                result.Add(new Rectangle(
                    ReadInt(payload, 4 + i * 16),
                    ReadInt(payload, 8 + i * 16),
                    ReadInt(payload, 12 + i * 16),
                    ReadInt(payload, 16 + i * 16)));
            }
            return result;
        }

        public static void WriteInt(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)((value >> 24) & 0xFF);
            buffer[offset + 1] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 3] = (byte)(value & 0xFF);
        }

        public static int ReadInt(byte[] buffer, int offset)
        {
            return (buffer[offset] << 24) | (buffer[offset + 1] << 16) |
                   (buffer[offset + 2] << 8) | buffer[offset + 3];
        }

        public static void WriteLong(byte[] buffer, int offset, long value)
        {
            WriteInt(buffer, offset, (int)((value >> 32) & 0xFFFFFFFF));
            WriteInt(buffer, offset + 4, (int)(value & 0xFFFFFFFF));
        }

        public static long ReadLong(byte[] buffer, int offset)
        {
            return ((long)ReadInt(buffer, offset) << 32) | (uint)ReadInt(buffer, offset + 4);
        }
    }
}
