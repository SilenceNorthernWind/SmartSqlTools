using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace SmartSqlTools.Tools3000.Capture
{
    /// <summary>
    /// 单帧 GIF 数据（索引色，1 字节/像素）。
    /// </summary>
    public sealed class GifFrame
    {
        public int Width { get; private set; }
        public int Height { get; private set; }
        public byte[] Indices { get; private set; }

        public static GifFrame FromBitmap(Bitmap source, int maxPixels = 1500000)
        {
            if (source == null)
            {
                return null;
            }
            var work = source;
            var dispose = false;
            if ((long)source.Width * source.Height > maxPixels)
            {
                var scale = Math.Sqrt((double)maxPixels / (source.Width * source.Height));
                var width = Math.Max(1, (int)(source.Width * scale));
                var height = Math.Max(1, (int)(source.Height * scale));
                work = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(work))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.CompositingQuality = CompositingQuality.HighQuality;
                    graphics.DrawImage(source, 0, 0, width, height);
                }
                dispose = true;
            }

            try
            {
                var frame = new GifFrame
                {
                    Width = work.Width,
                    Height = work.Height,
                    Indices = new byte[work.Width * work.Height]
                };
                var rect = new Rectangle(0, 0, work.Width, work.Height);
                var data = work.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    var raw = new byte[data.Stride * work.Height];
                    Marshal.Copy(data.Scan0, raw, 0, raw.Length);
                    var index = 0;
                    for (var y = 0; y < work.Height; y++)
                    {
                        var row = y * data.Stride;
                        for (var x = 0; x < work.Width; x++)
                        {
                            var b = raw[row + x * 3];
                            var g = raw[row + x * 3 + 1];
                            var r = raw[row + x * 3 + 2];
                            frame.Indices[index++] = GifPalette.Index(r, g, b);
                        }
                    }
                }
                finally
                {
                    work.UnlockBits(data);
                }
                return frame;
            }
            finally
            {
                if (dispose)
                {
                    work.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// 6×6×6 网页安全色板（216 色），映射为常数时间。
    /// </summary>
    public static class GifPalette
    {
        public static readonly byte[] Table = BuildTable();

        private static byte[] BuildTable()
        {
            var table = new byte[256 * 3];
            var i = 0;
            for (var r = 0; r < 6; r++)
            {
                for (var g = 0; g < 6; g++)
                {
                    for (var b = 0; b < 6; b++)
                    {
                        table[i++] = (byte)(r * 51);
                        table[i++] = (byte)(g * 51);
                        table[i++] = (byte)(b * 51);
                    }
                }
            }
            // 剩余 40 个槽位填灰度，便于接近黑白的画面
            for (var v = 0; v < 40; v++)
            {
                var level = (byte)(v * 255 / 39);
                table[i++] = level;
                table[i++] = level;
                table[i++] = level;
            }
            return table;
        }

        public static byte Index(int r, int g, int b)
        {
            var ri = (r + 25) / 51;
            var gi = (g + 25) / 51;
            var bi = (b + 25) / 51;
            if (ri > 5) ri = 5;
            if (gi > 5) gi = 5;
            if (bi > 5) bi = 5;
            return (byte)(ri * 36 + gi * 6 + bi);
        }
    }

    /// <summary>
    /// 最小 GIF89a 动画编码器：全局 256 色调色板 + LZW + 无限循环。
    /// </summary>
    public static class GifEncoder
    {
        public static void Save(string path, IList<GifFrame> frames, int delayCentiseconds)
        {
            if (frames == null || frames.Count == 0)
            {
                throw new ArgumentException("没有可编码的帧");
            }
            var width = frames[0].Width;
            var height = frames[0].Height;
            delayCentiseconds = Math.Max(2, delayCentiseconds);

            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                WriteAscii(stream, "GIF89a");
                WriteShort(stream, width);
                WriteShort(stream, height);
                stream.WriteByte(0xF7); // 全局色表 1 项，颜色深度 7，色表大小 7（256）
                stream.WriteByte(0x00);
                stream.WriteByte(0x00);
                stream.Write(GifPalette.Table, 0, GifPalette.Table.Length);

                // NETSCAPE2.0 循环扩展
                stream.Write(new byte[] { 0x21, 0xFF, 0x0B }, 0, 3);
                WriteAscii(stream, "NETSCAPE2.0");
                stream.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 }, 0, 5);

                foreach (var frame in frames)
                {
                    // 图形控制扩展：处置方式 1，无透明色
                    stream.Write(new byte[] { 0x21, 0xF9, 0x04, 0x04 }, 0, 4);
                    WriteShort(stream, delayCentiseconds);
                    stream.Write(new byte[] { 0x00, 0x00 }, 0, 2);

                    stream.WriteByte(0x2C);
                    WriteShort(stream, 0);
                    WriteShort(stream, 0);
                    WriteShort(stream, width);
                    WriteShort(stream, height);
                    stream.WriteByte(0x00);

                    stream.WriteByte(0x08); // LZW 最小码长
                    var compressed = LzwEncode(frame.Indices, 8);
                    var offset = 0;
                    while (offset < compressed.Length)
                    {
                        var length = Math.Min(255, compressed.Length - offset);
                        stream.WriteByte((byte)length);
                        stream.Write(compressed, offset, length);
                        offset += length;
                    }
                    stream.WriteByte(0x00);
                }
                stream.WriteByte(0x3B);
            }
        }

        private static byte[] LzwEncode(byte[] indices, int minCodeSize)
        {
            using (var output = new MemoryStream())
            {
                var writer = new BitWriter(output);
                var clearCode = 1 << minCodeSize;
                var endCode = clearCode + 1;
                var codeSize = minCodeSize + 1;
                var nextCode = endCode + 1;
                var dictionary = new Dictionary<int, int>();

                writer.Write(clearCode, codeSize);
                if (indices.Length == 0)
                {
                    writer.Write(endCode, codeSize);
                    writer.Flush();
                    return output.ToArray();
                }

                var prefix = (int)indices[0];
                for (var i = 1; i < indices.Length; i++)
                {
                    var k = indices[i];
                    var key = (prefix << 8) | k;
                    if (dictionary.TryGetValue(key, out var code))
                    {
                        prefix = code;
                        continue;
                    }

                    writer.Write(prefix, codeSize);
                    if (nextCode < 4096)
                    {
                        dictionary[key] = nextCode;
                        nextCode++;
                        if (nextCode == (1 << codeSize) && codeSize < 12)
                        {
                            codeSize++;
                        }
                    }
                    else
                    {
                        writer.Write(clearCode, codeSize);
                        dictionary.Clear();
                        codeSize = minCodeSize + 1;
                        nextCode = endCode + 1;
                    }
                    prefix = k;
                }

                writer.Write(prefix, codeSize);
                writer.Write(endCode, codeSize);
                writer.Flush();
                return output.ToArray();
            }
        }

        private sealed class BitWriter
        {
            private readonly Stream _stream;
            private int _buffer;
            private int _bits;

            public BitWriter(Stream stream)
            {
                _stream = stream;
            }

            public void Write(int code, int size)
            {
                _buffer |= code << _bits;
                _bits += size;
                while (_bits >= 8)
                {
                    _stream.WriteByte((byte)(_buffer & 0xFF));
                    _buffer >>= 8;
                    _bits -= 8;
                }
            }

            public void Flush()
            {
                if (_bits > 0)
                {
                    _stream.WriteByte((byte)(_buffer & 0xFF));
                    _buffer = 0;
                    _bits = 0;
                }
            }
        }

        private static void WriteAscii(Stream stream, string text)
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void WriteShort(Stream stream, int value)
        {
            stream.WriteByte((byte)(value & 0xFF));
            stream.WriteByte((byte)((value >> 8) & 0xFF));
        }
    }
}
