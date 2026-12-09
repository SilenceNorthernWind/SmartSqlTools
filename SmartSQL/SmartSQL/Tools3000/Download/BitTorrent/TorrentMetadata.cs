using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SmartSqlTools.Tools3000.Download.BitTorrent
{
    public sealed class TorrentFile
    {
        public string Path { get; set; }
        public long Length { get; set; }
        public long Offset { get; set; }
    }

    /// <summary>
    /// 从 info 字典解析出的种子元数据（单文件 / 多文件）。
    /// </summary>
    public sealed class TorrentMetadata
    {
        public byte[] InfoBytes { get; private set; }
        public byte[] InfoHash { get; private set; }
        public string Name { get; private set; }
        public long PieceLength { get; private set; }
        public List<byte[]> PieceHashes { get; private set; }
        public List<TorrentFile> Files { get; private set; }
        public long TotalLength { get; private set; }
        public bool IsMultiFile { get; private set; }

        public int PieceCount => PieceHashes.Count;

        public long GetPieceSize(int index)
        {
            if (index < 0 || index >= PieceHashes.Count)
            {
                return 0;
            }
            if (index == PieceHashes.Count - 1)
            {
                return TotalLength - index * PieceLength;
            }
            return PieceLength;
        }

        public static TorrentMetadata FromInfoBytes(byte[] infoBytes)
        {
            var root = Bencode.Decode(infoBytes) as Bencode.BDictionary;
            if (root == null)
            {
                throw new InvalidDataException("种子 info 不是字典");
            }
            var metadata = new TorrentMetadata
            {
                InfoBytes = infoBytes,
                InfoHash = Sha1(infoBytes),
                Name = Text(root, "name.utf-8") ?? Text(root, "name") ?? "torrent",
                PieceLength = Number(root, "piece length"),
                PieceHashes = new List<byte[]>(),
                Files = new List<TorrentFile>()
            };
            if (metadata.PieceLength <= 0)
            {
                throw new InvalidDataException("种子 piece length 非法");
            }

            var pieces = root.TryGetValue("pieces", out var piecesValue) ? piecesValue as byte[] : null;
            if (pieces == null || pieces.Length == 0 || pieces.Length % 20 != 0)
            {
                throw new InvalidDataException("种子 pieces 字段非法");
            }
            for (var i = 0; i < pieces.Length; i += 20)
            {
                var hash = new byte[20];
                Buffer.BlockCopy(pieces, i, hash, 0, 20);
                metadata.PieceHashes.Add(hash);
            }

            if (root.TryGetValue("files", out var filesValue) && filesValue is List<object> files)
            {
                metadata.IsMultiFile = true;
                long offset = 0;
                foreach (var item in files)
                {
                    if (!(item is Bencode.BDictionary file))
                    {
                        continue;
                    }
                    var length = Number(file, "length");
                    var relative = BuildPath(file);
                    metadata.Files.Add(new TorrentFile { Path = relative, Length = length, Offset = offset });
                    offset += length;
                }
                metadata.TotalLength = offset;
            }
            else
            {
                var length = Number(root, "length");
                metadata.Files.Add(new TorrentFile { Path = metadata.Name, Length = length, Offset = 0 });
                metadata.TotalLength = length;
            }

            if (metadata.TotalLength <= 0)
            {
                throw new InvalidDataException("种子文件总长度非法");
            }
            var expectedPieces = (int)((metadata.TotalLength + metadata.PieceLength - 1) / metadata.PieceLength);
            if (metadata.PieceHashes.Count != expectedPieces)
            {
                throw new InvalidDataException("种子 pieces 数量与文件长度不匹配");
            }
            return metadata;
        }

        private static string BuildPath(Bencode.BDictionary file)
        {
            var parts = new List<string>();
            if (file.TryGetValue("path.utf-8", out var utf8) && utf8 is List<object> utf8Parts)
            {
                foreach (var part in utf8Parts)
                {
                    parts.Add(Encoding.UTF8.GetString(part as byte[] ?? Array.Empty<byte>()));
                }
            }
            else if (file.TryGetValue("path", out var raw) && raw is List<object> rawParts)
            {
                foreach (var part in rawParts)
                {
                    parts.Add(Encoding.UTF8.GetString(part as byte[] ?? Array.Empty<byte>()));
                }
            }
            return string.Join(Path.DirectorySeparatorChar.ToString(), parts);
        }

        private static string Text(Bencode.BDictionary dictionary, string key)
        {
            if (dictionary.TryGetValue(key, out var value) && value is byte[] bytes)
            {
                return Encoding.UTF8.GetString(bytes);
            }
            return null;
        }

        private static long Number(Bencode.BDictionary dictionary, string key)
        {
            if (dictionary.TryGetValue(key, out var value))
            {
                try
                {
                    return Convert.ToInt64(value);
                }
                catch
                {
                    return 0;
                }
            }
            return 0;
        }

        public static byte[] Sha1(byte[] data)
        {
            using (var sha = SHA1.Create())
            {
                return sha.ComputeHash(data);
            }
        }

        public static string ToHex(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
            {
                builder.Append(b.ToString("x2"));
            }
            return builder.ToString();
        }

        public static bool HashEquals(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length)
            {
                return false;
            }
            var diff = 0;
            for (var i = 0; i < left.Length; i++)
            {
                diff |= left[i] ^ right[i];
            }
            return diff == 0;
        }

        /// <summary>
        /// 生成测试或调试用的信息哈希（info 字典原始字节）。
        /// </summary>
        public static byte[] HashInfo(object infoDictionary)
        {
            return Sha1(Bencode.Encode(infoDictionary));
        }
    }
}
