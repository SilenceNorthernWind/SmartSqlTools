using System;
using System.Collections.Generic;
using System.Text;

namespace SmartSqlTools.Tools3000.Download.BitTorrent
{
    /// <summary>
    /// 磁力链接解析：btih（十六进制或 Base32）、显示名称与 tracker 列表。
    /// </summary>
    public sealed class MagnetLink
    {
        public byte[] InfoHash { get; private set; }
        public string DisplayName { get; private set; }
        public List<string> Trackers { get; } = new List<string>();

        public static MagnetLink Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                !text.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException("不是合法的磁力链接");
            }
            var link = new MagnetLink();
            var query = text.Substring(8);
            foreach (var part in query.Split('&'))
            {
                if (string.IsNullOrEmpty(part))
                {
                    continue;
                }
                var separator = part.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }
                var key = Uri.UnescapeDataString(part.Substring(0, separator)).ToLowerInvariant();
                var value = Uri.UnescapeDataString(part.Substring(separator + 1));
                switch (key)
                {
                    case "xt":
                        if (value.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase))
                        {
                            link.InfoHash = ParseHash(value.Substring(9));
                        }
                        break;
                    case "dn":
                        link.DisplayName = value;
                        break;
                    case "tr":
                        if (!string.IsNullOrWhiteSpace(value) && !link.Trackers.Contains(value))
                        {
                            link.Trackers.Add(value);
                        }
                        break;
                }
            }
            if (link.InfoHash == null || link.InfoHash.Length != 20)
            {
                throw new FormatException("磁力链接缺少合法的 btih");
            }
            return link;
        }

        private static byte[] ParseHash(string value)
        {
            value = value.Trim();
            if (value.Length == 40)
            {
                var hash = new byte[20];
                for (var i = 0; i < 20; i++)
                {
                    hash[i] = Convert.ToByte(value.Substring(i * 2, 2), 16);
                }
                return hash;
            }
            if (value.Length == 32)
            {
                return Base32Decode(value);
            }
            throw new FormatException("btih 长度不正确");
        }

        private static byte[] Base32Decode(string text)
        {
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
            var result = new List<byte>();
            var buffer = 0;
            var bits = 0;
            foreach (var raw in text.ToUpperInvariant())
            {
                var index = alphabet.IndexOf(raw);
                if (index < 0)
                {
                    throw new FormatException("btih Base32 字符非法");
                }
                buffer = (buffer << 5) | index;
                bits += 5;
                if (bits >= 8)
                {
                    bits -= 8;
                    result.Add((byte)((buffer >> bits) & 0xFF));
                }
            }
            return result.ToArray();
        }
    }
}
