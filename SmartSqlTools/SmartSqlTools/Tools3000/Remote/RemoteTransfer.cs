using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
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
                    var safeName = Sanitize(Path.GetFileName(name));
                    if (string.IsNullOrWhiteSpace(safeName))
                    {
                        safeName = "接收文件";
                    }
                    var path = Path.Combine(_folder, safeName);
                    var index = 1;
                    while (File.Exists(path))
                    {
                        path = Path.Combine(_folder,
                            Path.GetFileNameWithoutExtension(safeName) + "(" + index++ + ")" + Path.GetExtension(safeName));
                    }
                    _files[id] = new IncomingFile
                    {
                        Path = path,
                        Length = length,
                        Stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)
                    };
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
                    if (file.Stream.Position != offset)
                    {
                        file.Stream.Position = offset;
                    }
                    file.Stream.Write(data, 0, data.Length);
                    file.Written += data.Length;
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
                        file.Stream.Dispose();
                        path = file.Path;
                        _files.Remove(id);
                    }
                }
                if (path != null)
                {
                    FileReceived?.Invoke(this, path);
                }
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

        public static byte[] BuildOffer(int id, string name, long length)
        {
            var nameBytes = Encoding.UTF8.GetBytes(Path.GetFileName(name));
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
            var id = new Random().Next(1, int.MaxValue);
            foreach (var path in paths)
            {
                if (!File.Exists(path))
                {
                    continue;
                }
                var info = new FileInfo(path);
                send(RemoteProtocol.TypeFileOffer, BuildOffer(id, info.Name, info.Length));
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var buffer = new byte[64 * 1024];
                    long offset = 0;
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
                    }
                }
                send(RemoteProtocol.TypeFileDone, BuildId(id));
                id++;
            }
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
