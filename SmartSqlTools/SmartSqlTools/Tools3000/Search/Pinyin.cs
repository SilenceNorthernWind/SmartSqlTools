using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace SmartSqlTools.Tools3000.Search
{
    /// <summary>
    /// 汉字拼音表（数据取自 pinyin-data，MIT）。
    /// 只覆盖 U+4E00..U+9FFF；每个字保留前三个读音，用于全拼和首字母搜索。
    /// </summary>
    public static class Pinyin
    {
        private const int TableStart = 0x4E00;
        private const int TableCount = 20992;
        private static readonly string[] Syllables;
        private static readonly uint[] Readings;
        private static readonly uint[] Initials;
        private static bool _loaded;

        static Pinyin()
        {
            try
            {
                var assembly = typeof(Pinyin).Assembly;
                var name = assembly.GetManifestResourceNames()
                    .FirstOrDefault(x => x.EndsWith("PinyinData.bin", StringComparison.OrdinalIgnoreCase));
                if (name == null)
                {
                    return;
                }

                using (var stream = assembly.GetManifestResourceStream(name))
                using (var reader = new BinaryReader(stream, Encoding.ASCII))
                {
                    if (new string(reader.ReadChars(4)) != "PYT1")
                    {
                        return;
                    }
                    var count = reader.ReadInt32();
                    var syllableCount = reader.ReadUInt16();
                    var syllables = new string[syllableCount];
                    for (var i = 0; i < syllableCount; i++)
                    {
                        syllables[i] = Encoding.ASCII.GetString(reader.ReadBytes(reader.ReadByte()));
                    }
                    var readings = new uint[count];
                    for (var i = 0; i < count; i++)
                    {
                        readings[i] = reader.ReadUInt32();
                    }
                    var initials = new uint[count];
                    for (var i = 0; i < count; i++)
                    {
                        initials[i] = reader.ReadUInt32();
                    }

                    Syllables = syllables;
                    Readings = readings;
                    Initials = initials;
                    _loaded = count == TableCount;
                }
            }
            catch
            {
                // 资源缺失时退化为普通包含匹配
                _loaded = false;
            }
        }

        public static bool IsHan(char c)
        {
            return c >= TableStart && c < TableStart + TableCount;
        }

        /// <summary>
        /// 主读音（没有读音时返回空串）。
        /// </summary>
        public static string PrimarySyllable(char c)
        {
            if (!_loaded || !IsHan(c))
            {
                return string.Empty;
            }
            var value = Readings[c - TableStart];
            var index = (int)(value & 0x3FF);
            if (index <= 0 || index > Syllables.Length)
            {
                return string.Empty;
            }
            return Syllables[index - 1];
        }

        public static string PrimaryInitial(char c)
        {
            var syllable = PrimarySyllable(c);
            return syllable.Length == 0 ? string.Empty : syllable.Substring(0, 1);
        }

        /// <summary>
        /// 该字所有读音的首字母（升序）。
        /// </summary>
        public static IEnumerable<char> AllInitials(char c)
        {
            if (!_loaded || !IsHan(c))
            {
                yield break;
            }
            var bits = Initials[c - TableStart];
            for (var i = 0; i < 26; i++)
            {
                if ((bits & (1u << i)) != 0)
                {
                    yield return (char)('a' + i);
                }
            }
        }

        /// <summary>
        /// 全拼：汉字取主读音，其他字符保留字母和数字，忽略分隔符。
        /// </summary>
        public static string ToFullPinyin(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            var builder = new StringBuilder(text.Length * 3);
            foreach (var c in text)
            {
                if (IsHan(c))
                {
                    builder.Append(PrimarySyllable(c));
                }
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                {
                    builder.Append(char.ToLowerInvariant(c));
                }
            }
            return builder.ToString();
        }

        /// <summary>
        /// 首字母：汉字取主读音首字母，字母和数字原样保留。
        /// </summary>
        public static string ToInitials(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            var builder = new StringBuilder(text.Length);
            var inLatinWord = false;
            foreach (var c in text)
            {
                if (IsHan(c))
                {
                    inLatinWord = false;
                    builder.Append(PrimaryInitial(c));
                }
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                {
                    // 英文按单词取首字母：Visual Studio Code -> vsc
                    if (!inLatinWord)
                    {
                        builder.Append(char.ToLowerInvariant(c));
                    }
                    inLatinWord = true;
                }
                else if (c >= '0' && c <= '9')
                {
                    inLatinWord = false;
                    builder.Append(c);
                }
                else
                {
                    inLatinWord = false;
                }
            }
            return builder.ToString();
        }
    }
}
