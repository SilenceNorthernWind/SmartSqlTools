using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SmartSqlTools.Tools3000.Download.BitTorrent
{
    /// <summary>
    /// .torrent 文件解析：取出 info 字典原始字节（用于 info_hash）、显示名与 tracker 列表。
    /// </summary>
    public sealed class TorrentDocument
    {
        public byte[] InfoBytes { get; private set; }
        public byte[] InfoHash { get; private set; }
        public string Name { get; private set; }
        public List<string> Trackers { get; } = new List<string>();

        public static TorrentDocument Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                throw new FileNotFoundException("种子文件不存在", path);
            }
            return FromBytes(File.ReadAllBytes(path));
        }

        public static TorrentDocument FromBytes(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                throw new InvalidDataException("种子文件为空");
            }
            var root = Bencode.Decode(data) as Bencode.BDictionary;
            if (root == null)
            {
                throw new InvalidDataException("不是合法的 .torrent 文件");
            }
            if (!root.TryGetValue("info", out var infoValue) || !(infoValue is Bencode.BDictionary info))
            {
                throw new InvalidDataException("种子缺少 info 字典");
            }
            if (info.RawEnd <= info.RawStart || info.RawEnd > data.Length)
            {
                throw new InvalidDataException("种子 info 字典范围非法");
            }

            var document = new TorrentDocument
            {
                InfoBytes = Slice(data, info.RawStart, info.RawEnd),
                Name = ReadText(info, "name.utf-8") ?? ReadText(info, "name") ?? "torrent"
            };
            document.InfoHash = Sha1(document.InfoBytes);

            if (root.TryGetValue("announce", out var announce) && announce is byte[] single)
            {
                AddTracker(document, Encoding.UTF8.GetString(single));
            }
            if (root.TryGetValue("announce-list", out var announceList) && announceList is List<object> tiers)
            {
                foreach (var tier in tiers)
                {
                    if (tier is List<object> urls)
                    {
                        foreach (var url in urls)
                        {
                            if (url is byte[] bytes)
                            {
                                AddTracker(document, Encoding.UTF8.GetString(bytes));
                            }
                        }
                    }
                }
            }
            return document;
        }

        private static void AddTracker(TorrentDocument document, string tracker)
        {
            tracker = (tracker ?? string.Empty).Trim();
            if (tracker.Length > 0 && !document.Trackers.Contains(tracker))
            {
                document.Trackers.Add(tracker);
            }
        }

        private static string ReadText(Bencode.BDictionary dictionary, string key)
        {
            if (!dictionary.TryGetValue(key, out var value) || !(value is byte[] bytes))
            {
                return null;
            }
            return Encoding.UTF8.GetString(bytes);
        }

        private static byte[] Slice(byte[] data, int start, int end)
        {
            var result = new byte[end - start];
            Buffer.BlockCopy(data, start, result, 0, result.Length);
            return result;
        }

        private static byte[] Sha1(byte[] data)
        {
            using (var sha = SHA1.Create())
            {
                return sha.ComputeHash(data);
            }
        }
    }
}
