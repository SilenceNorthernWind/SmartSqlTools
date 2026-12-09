using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SmartSqlTools.Tools3000.Download.BitTorrent
{
    /// <summary>
    /// 最小 Bencode 编解码器。字典保留原始字节区间，便于取出 info 字典的原始切片计算 info_hash。
    /// </summary>
    public static class Bencode
    {
        public sealed class BDictionary : Dictionary<string, object>
        {
            public int RawStart { get; set; }
            public int RawEnd { get; set; }
        }

        public static object Decode(byte[] data)
        {
            var position = 0;
            var value = Parse(data, ref position);
            if (position != data.Length)
            {
                throw new InvalidDataException("Bencode 数据尾部存在多余字节");
            }
            return value;
        }

        public static object DecodePrefix(byte[] data, out int consumed)
        {
            var position = 0;
            var value = Parse(data, ref position);
            consumed = position;
            return value;
        }

        private static object Parse(byte[] data, ref int position)
        {
            if (position >= data.Length)
            {
                throw new InvalidDataException("Bencode 数据不完整");
            }
            var marker = data[position];
            switch (marker)
            {
                case (byte)'i':
                    position++;
                    var end = IndexOf(data, (byte)'e', position);
                    if (end < 0)
                    {
                        throw new InvalidDataException("整数缺少结束符");
                    }
                    var number = long.Parse(Encoding.ASCII.GetString(data, position, end - position));
                    position = end + 1;
                    return number;
                case (byte)'l':
                    position++;
                    var list = new List<object>();
                    while (position < data.Length && data[position] != (byte)'e')
                    {
                        list.Add(Parse(data, ref position));
                    }
                    position++;
                    return list;
                case (byte)'d':
                    var start = position;
                    position++;
                    var dictionary = new BDictionary { RawStart = start };
                    while (position < data.Length && data[position] != (byte)'e')
                    {
                        var key = ParseBytes(data, ref position);
                        var value = Parse(data, ref position);
                        dictionary[Encoding.UTF8.GetString(key)] = value;
                    }
                    position++;
                    dictionary.RawEnd = position;
                    return dictionary;
                default:
                    return ParseBytes(data, ref position);
            }
        }

        private static byte[] ParseBytes(byte[] data, ref int position)
        {
            var separator = IndexOf(data, (byte)':', position);
            if (separator < 0)
            {
                throw new InvalidDataException("字符串缺少长度分隔符");
            }
            var length = int.Parse(Encoding.ASCII.GetString(data, position, separator - position));
            var start = separator + 1;
            if (start + length > data.Length)
            {
                throw new InvalidDataException("字符串长度越界");
            }
            var value = new byte[length];
            Buffer.BlockCopy(data, start, value, 0, length);
            position = start + length;
            return value;
        }

        private static int IndexOf(byte[] data, byte value, int start)
        {
            for (var i = start; i < data.Length; i++)
            {
                if (data[i] == value)
                {
                    return i;
                }
            }
            return -1;
        }

        public static byte[] Encode(object value)
        {
            using (var stream = new MemoryStream())
            {
                EncodeTo(stream, value);
                return stream.ToArray();
            }
        }

        public static void EncodeTo(Stream stream, object value)
        {
            if (value == null)
            {
                return;
            }
            if (value is string text)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                WriteBytes(stream, bytes);
                return;
            }
            if (value is byte[] binary)
            {
                WriteBytes(stream, binary);
                return;
            }
            if (value is int || value is long || value is short || value is byte)
            {
                var ascii = Encoding.ASCII.GetBytes("i" + Convert.ToInt64(value) + "e");
                stream.Write(ascii, 0, ascii.Length);
                return;
            }
            if (value is bool flag)
            {
                EncodeTo(stream, flag ? 1L : 0L);
                return;
            }
            if (value is IDictionary<string, object> dictionary)
            {
                stream.WriteByte((byte)'d');
                foreach (var pair in dictionary)
                {
                    WriteBytes(stream, Encoding.UTF8.GetBytes(pair.Key));
                    EncodeTo(stream, pair.Value);
                }
                stream.WriteByte((byte)'e');
                return;
            }
            if (value is System.Collections.IEnumerable list && !(value is byte[]))
            {
                stream.WriteByte((byte)'l');
                foreach (var item in list)
                {
                    EncodeTo(stream, item);
                }
                stream.WriteByte((byte)'e');
                return;
            }
            throw new InvalidOperationException("无法编码的 Bencode 类型：" + value.GetType());
        }

        private static void WriteBytes(Stream stream, byte[] bytes)
        {
            var prefix = Encoding.ASCII.GetBytes(bytes.Length + ":");
            stream.Write(prefix, 0, prefix.Length);
            stream.Write(bytes, 0, bytes.Length);
        }
    }
}
