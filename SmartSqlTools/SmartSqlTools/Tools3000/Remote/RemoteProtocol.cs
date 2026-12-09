using System;
using System.IO;
using System.Security.Cryptography;

namespace SmartSqlTools.Tools3000.Remote
{
    internal sealed class RemoteMessage
    {
        public byte Type;
        public byte[] Payload;
    }

    /// <summary>
    /// 远程控制消息帧：
    /// Magic(4 "SST1") + Version(1) + Type(1) + Flags(1) + Length(4 大端) + HMAC-SHA256(32) + Payload。
    /// HMAC 覆盖 Magic..Length 与 Payload，即使传输层被替换也能发现篡改。
    /// Flags bit0 表示 Payload 已用 PSK 派生的 AES-256-CBC 加密（TLS 不可用时的降级通道）。
    /// </summary>
    internal static class RemoteProtocol
    {
        public const byte TypeScreen = 1;
        public const byte TypeMouseMove = 2;
        public const byte TypeMouseButton = 3;
        public const byte TypeWheel = 4;
        public const byte TypeKey = 5;
        public const byte TypeClipboardText = 6;
        public const byte TypeHostInfo = 7;
        public const byte TypeStop = 9;
        public const byte TypeClipboardImage = 10;
        public const byte TypeFileOffer = 11;
        public const byte TypeFileChunk = 12;
        public const byte TypeFileDone = 13;
        public const byte TypeFullscreen = 14;
        public const byte TypeMonitorLayout = 15;
        public const byte TypeAudio = 16;
        public const byte TypeAudioControl = 17;
        public const byte TypeSessionLocked = 18;
        public const byte TypeApprovalRequest = 20;
        public const byte TypeApprovalResult = 21;
        public const byte TypeSessionReady = 22;

        public const int MaxPayload = 32 * 1024 * 1024;
        internal const int HeaderLength = 43;
        internal const byte ProtocolVersion = 1;
        internal static readonly byte[] Magic = { (byte)'S', (byte)'S', (byte)'T', (byte)'1' };

        public static int ReadInt(byte[] payload, int offset)
        {
            return (payload[offset] << 24) | (payload[offset + 1] << 16) | (payload[offset + 2] << 8) | payload[offset + 3];
        }

        public static void WriteInt(byte[] payload, int offset, int value)
        {
            payload[offset] = (byte)((value >> 24) & 0xFF);
            payload[offset + 1] = (byte)((value >> 16) & 0xFF);
            payload[offset + 2] = (byte)((value >> 8) & 0xFF);
            payload[offset + 3] = (byte)(value & 0xFF);
        }
    }

    /// <summary>
    /// 帧编解码：负责 HMAC、可选 AES 加密与长度校验。
    /// </summary>
    internal sealed class RemoteFrameCodec
    {
        private readonly byte[] _macKey;
        private readonly byte[] _encKey;
        private readonly bool _encryptPayload;
        private readonly object _writeLock = new object();

        public RemoteFrameCodec(byte[] keyMaterial, bool encryptPayload)
        {
            using (var sha = SHA512.Create())
            {
                var material = sha.ComputeHash(keyMaterial ?? Array.Empty<byte>());
                _macKey = new byte[32];
                _encKey = new byte[32];
                Buffer.BlockCopy(material, 0, _macKey, 0, 32);
                Buffer.BlockCopy(material, 32, _encKey, 0, 32);
            }
            _encryptPayload = encryptPayload;
        }

        public void Write(Stream stream, byte type, byte[] payload)
        {
            payload = payload ?? Array.Empty<byte>();
            var sealedPayload = _encryptPayload ? Encrypt(payload) : payload;
            if (sealedPayload.Length > RemoteProtocol.MaxPayload)
            {
                throw new InvalidDataException("远程消息过长");
            }

            var header = new byte[RemoteProtocol.HeaderLength];
            Buffer.BlockCopy(RemoteProtocol.Magic, 0, header, 0, 4);
            header[4] = RemoteProtocol.ProtocolVersion;
            header[5] = type;
            header[6] = (byte)(_encryptPayload ? 1 : 0);
            var length = sealedPayload.Length;
            header[7] = (byte)((length >> 24) & 0xFF);
            header[8] = (byte)((length >> 16) & 0xFF);
            header[9] = (byte)((length >> 8) & 0xFF);
            header[10] = (byte)(length & 0xFF);

            var mac = ComputeMac(header, sealedPayload);
            Buffer.BlockCopy(mac, 0, header, 11, mac.Length);

            lock (_writeLock)
            {
                stream.Write(header, 0, header.Length);
                if (sealedPayload.Length > 0)
                {
                    stream.Write(sealedPayload, 0, sealedPayload.Length);
                }
                stream.Flush();
            }
        }

        public RemoteMessage Read(Stream stream)
        {
            var header = new byte[RemoteProtocol.HeaderLength];
            if (!ReadExact(stream, header, header.Length))
            {
                return null;
            }
            for (var i = 0; i < RemoteProtocol.Magic.Length; i++)
            {
                if (header[i] != RemoteProtocol.Magic[i])
                {
                    throw new InvalidDataException("远程消息 Magic 不匹配");
                }
            }
            if (header[4] != RemoteProtocol.ProtocolVersion)
            {
                throw new InvalidDataException("远程协议版本不支持：" + header[4]);
            }
            var type = header[5];
            var flags = header[6];
            var length = (header[7] << 24) | (header[8] << 16) | (header[9] << 8) | header[10];
            if (length < 0 || length > RemoteProtocol.MaxPayload)
            {
                throw new InvalidDataException("远程消息长度非法");
            }

            var payload = length == 0 ? Array.Empty<byte>() : new byte[length];
            if (length > 0 && !ReadExact(stream, payload, length))
            {
                return null;
            }

            var expected = ComputeMac(header, payload);
            var actual = new byte[32];
            Buffer.BlockCopy(header, 11, actual, 0, 32);
            if (!FixedTimeEquals(expected, actual))
            {
                throw new InvalidDataException("远程消息 HMAC 校验失败");
            }

            if ((flags & 1) != 0)
            {
                payload = Decrypt(payload);
            }
            return new RemoteMessage { Type = type, Payload = payload };
        }

        private byte[] ComputeMac(byte[] header, byte[] payload)
        {
            using (var hmac = new HMACSHA256(_macKey))
            {
                hmac.TransformBlock(header, 0, 11, null, 0);
                hmac.TransformFinalBlock(payload, 0, payload.Length);
                return hmac.Hash;
            }
        }

        private byte[] Encrypt(byte[] payload)
        {
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = _encKey;
                aes.GenerateIV();
                var iv = aes.IV;
                using (var encryptor = aes.CreateEncryptor())
                {
                    var cipher = encryptor.TransformFinalBlock(payload, 0, payload.Length);
                    var result = new byte[iv.Length + cipher.Length];
                    Buffer.BlockCopy(iv, 0, result, 0, iv.Length);
                    Buffer.BlockCopy(cipher, 0, result, iv.Length, cipher.Length);
                    return result;
                }
            }
        }

        private byte[] Decrypt(byte[] payload)
        {
            if (payload.Length < 16)
            {
                throw new InvalidDataException("加密消息长度非法");
            }
            var iv = new byte[16];
            Buffer.BlockCopy(payload, 0, iv, 0, 16);
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = _encKey;
                aes.IV = iv;
                using (var decryptor = aes.CreateDecryptor())
                {
                    return decryptor.TransformFinalBlock(payload, 16, payload.Length - 16);
                }
            }
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int count)
        {
            var offset = 0;
            while (offset < count)
            {
                var read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    return false;
                }
                offset += read;
            }
            return true;
        }

        internal static bool FixedTimeEquals(byte[] left, byte[] right)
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
    }

    /// <summary>
    /// 传输层之上的加密封装：统一写读帧，并附带配对信息（验证码 / 加密方式 / 对端指纹）。
    /// </summary>
    public sealed class RemoteChannel : IDisposable
    {
        private readonly RemoteFrameCodec _codec;

        internal RemoteChannel(Stream stream, RemoteFrameCodec codec, SecureP2PTransport transport)
        {
            Stream = stream;
            _codec = codec;
            Transport = transport;
        }

        internal Stream Stream { get; }

        public SecureP2PTransport Transport { get; }

        public string VerificationCode => Transport?.VerificationCode;

        public string Cipher => Transport?.Cipher;

        public string RemoteFingerprint => Transport?.RemoteFingerprint;

        public void Write(byte type, byte[] payload)
        {
            _codec.Write(Stream, type, payload);
        }

        internal RemoteMessage Read()
        {
            return _codec.Read(Stream);
        }

        public void Dispose()
        {
            Transport?.Dispose();
        }
    }
}
