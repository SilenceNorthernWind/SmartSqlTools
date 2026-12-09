using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SmartSqlTools.Tools3000.Download.BitTorrent
{
    /// <summary>
    /// 单个 peer 的连接：握手、ut_metadata 元数据交换、按块请求并校验 piece。
    /// 仅实现下载所需的 BEP 3 / BEP 10 / BEP 9 子集，不做上传与加密。
    /// </summary>
    public sealed class PeerSession : IDisposable
    {
        private const int BlockSize = 16 * 1024;
        private const int MaxMessageSize = 8 * 1024 * 1024;
        private const int OurMetadataId = 1;

        private readonly byte[] _infoHash;
        private readonly byte[] _peerId;
        private readonly object _sendLock = new object();
        private TcpClient _client;
        private NetworkStream _stream;
        private byte[] _bitfield;

        public IPEndPoint EndPoint { get; }
        public bool SupportsExtensions { get; private set; }
        public int RemoteMetadataId { get; private set; } = -1;
        public long MetadataSize { get; private set; }
        public bool RemoteChoking { get; private set; } = true;
        public bool HasBitfield => _bitfield != null;

        public PeerSession(IPEndPoint endPoint, byte[] infoHash, byte[] peerId)
        {
            EndPoint = endPoint;
            _infoHash = infoHash;
            _peerId = peerId;
        }

        public void Connect(TimeSpan timeout)
        {
            _client = new TcpClient { NoDelay = true };
            var result = _client.BeginConnect(EndPoint.Address, EndPoint.Port, null, null);
            if (!result.AsyncWaitHandle.WaitOne(timeout))
            {
                throw new IOException("连接 peer 超时：" + EndPoint);
            }
            _client.EndConnect(result);
            _stream = _client.GetStream();
            _stream.ReadTimeout = (int)timeout.TotalMilliseconds;
            _stream.WriteTimeout = (int)timeout.TotalMilliseconds;
        }

        public void Handshake(TimeSpan timeout)
        {
            var packet = new byte[68];
            packet[0] = 19;
            Encoding.ASCII.GetBytes("BitTorrent protocol").CopyTo(packet, 1);
            packet[25] |= 0x10; // BEP 10 extension protocol（reserved[5]）
            Buffer.BlockCopy(_infoHash, 0, packet, 28, 20);
            Buffer.BlockCopy(_peerId, 0, packet, 48, 20);
            WriteRaw(packet);

            var response = ReadExact(68);
            if (response == null || response[0] != 19)
            {
                throw new IOException("peer 握手响应非法");
            }
            var protocol = Encoding.ASCII.GetString(response, 1, 19);
            if (protocol != "BitTorrent protocol")
            {
                throw new IOException("peer 协议不匹配");
            }
            var remoteHash = new byte[20];
            Buffer.BlockCopy(response, 28, remoteHash, 0, 20);
            if (!TorrentMetadata.HashEquals(remoteHash, _infoHash))
            {
                throw new IOException("peer info_hash 不匹配");
            }
            SupportsExtensions = (response[25] & 0x10) != 0;
            if (SupportsExtensions)
            {
                SendExtensionHandshake();
            }
        }

        private void SendExtensionHandshake()
        {
            var payload = Bencode.Encode(new Dictionary<string, object>
            {
                ["m"] = new Dictionary<string, object> { ["ut_metadata"] = (long)OurMetadataId }
            });
            SendMessage(20, Prepend((byte)0, payload));
        }

        /// <summary>
        /// 通过 ut_metadata 拉取 info 字典原始字节。
        /// </summary>
        public byte[] FetchMetadata(TimeSpan timeout)
        {
            if (!SupportsExtensions)
            {
                throw new IOException("peer 不支持扩展协议");
            }
            var deadline = DateTime.UtcNow + timeout;
            while (RemoteMetadataId < 0 || MetadataSize <= 0)
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException("等待 peer 元数据握手超时");
                }
                var message = ReadMessage();
                if (message == null)
                {
                    throw new IOException("peer 在元数据握手阶段断开");
                }
                HandleControlMessage(message);
            }

            var metadata = new byte[MetadataSize];
            var pieceSize = 16 * 1024;
            var pieces = (int)((MetadataSize + pieceSize - 1) / pieceSize);
            for (var piece = 0; piece < pieces; piece++)
            {
                var request = Bencode.Encode(new Dictionary<string, object>
                {
                    ["msg_type"] = 0L,
                    ["piece"] = (long)piece
                });
                SendMessage(20, Prepend((byte)RemoteMetadataId, request));

                var offset = piece * pieceSize;
                var expected = (int)Math.Min(pieceSize, MetadataSize - offset);
                while (true)
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        throw new TimeoutException("拉取种子元数据超时");
                    }
                    var message = ReadMessage();
                    if (message == null)
                    {
                        throw new IOException("peer 在传输元数据时断开");
                    }
                    if (message.Length == 0)
                    {
                        continue;
                    }
                    if (message[0] == 20 && message.Length > 1 && message[1] == OurMetadataId)
                    {
                        var body = new byte[message.Length - 2];
                        Buffer.BlockCopy(message, 2, body, 0, body.Length);
                        var header = Bencode.DecodePrefix(body, out var consumed) as Bencode.BDictionary;
                        if (header == null)
                        {
                            throw new InvalidDataException("ut_metadata 响应头非法");
                        }
                        var type = Convert.ToInt64(header["msg_type"]);
                        if (type == 2)
                        {
                            throw new InvalidDataException("peer 拒绝提供元数据");
                        }
                        if (type != 1)
                        {
                            continue;
                        }
                        var responsePiece = Convert.ToInt32(header["piece"]);
                        if (responsePiece != piece)
                        {
                            continue;
                        }
                        var available = body.Length - consumed;
                        if (available < expected)
                        {
                            throw new InvalidDataException("ut_metadata 数据长度不足");
                        }
                        Buffer.BlockCopy(body, consumed, metadata, offset, expected);
                        break;
                    }
                    HandleControlMessage(message);
                }
            }

            if (!TorrentMetadata.HashEquals(TorrentMetadata.Sha1(metadata), _infoHash))
            {
                throw new InvalidDataException("种子元数据校验失败");
            }
            return metadata;
        }

        public bool HasPiece(int index)
        {
            if (_bitfield == null)
            {
                return true;
            }
            if (index < 0 || index / 8 >= _bitfield.Length)
            {
                return false;
            }
            return (_bitfield[index / 8] & (1 << (7 - index % 8))) != 0;
        }

        /// <summary>
        /// 下载一个 piece；失败时抛出异常，由调度器重新入队。
        /// </summary>
        public byte[] DownloadPiece(TorrentMetadata metadata, int index, TimeSpan timeout, CancellationToken token)
        {
            if (!HasPiece(index))
            {
                throw new IOException("peer 没有该 piece");
            }
            WaitForUnchoke(timeout, token);
            var pieceSize = (int)metadata.GetPieceSize(index);
            var buffer = new byte[pieceSize];
            var received = new bool[(pieceSize + BlockSize - 1) / BlockSize];
            var nextBlock = 0;
            var inFlight = 0;
            var remaining = received.Length;

            while (remaining > 0)
            {
                while (inFlight < 8 && nextBlock < received.Length)
                {
                    RequestBlock(index, nextBlock, pieceSize);
                    nextBlock++;
                    inFlight++;
                }
                var block = ReadPieceBlock(index, pieceSize, buffer, received, token);
                if (block >= 0)
                {
                    inFlight--;
                    remaining--;
                }
            }

            var hash = TorrentMetadata.Sha1(buffer);
            if (!TorrentMetadata.HashEquals(hash, metadata.PieceHashes[index]))
            {
                throw new InvalidDataException("piece " + index + " 校验失败");
            }
            return buffer;
        }

        private void RequestBlock(int index, int block, int pieceSize)
        {
            var begin = block * BlockSize;
            var length = Math.Min(BlockSize, pieceSize - begin);
            var request = new byte[12];
            WriteInt32(request, 0, index);
            WriteInt32(request, 4, begin);
            WriteInt32(request, 8, length);
            SendMessage(6, request);
        }

        private int ReadPieceBlock(int index, int pieceSize, byte[] buffer, bool[] received,
            CancellationToken token)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var message = ReadMessage();
                if (message == null)
                {
                    throw new IOException("peer 在下载过程中断开");
                }
                if (message.Length == 0)
                {
                    continue;
                }
                if (message[0] == 7)
                {
                    if (message.Length < 9)
                    {
                        continue;
                    }
                    var pieceIndex = ReadInt32(message, 1);
                    var begin = ReadInt32(message, 5);
                    var length = message.Length - 9;
                    if (pieceIndex != index || begin % BlockSize != 0)
                    {
                        continue;
                    }
                    var block = begin / BlockSize;
                    if (block < 0 || block >= received.Length || received[block])
                    {
                        continue;
                    }
                    if (begin + length > pieceSize)
                    {
                        continue;
                    }
                    Buffer.BlockCopy(message, 9, buffer, begin, length);
                    received[block] = true;
                    return block;
                }
                HandleControlMessage(message);
                if (message[0] == 0)
                {
                    throw new IOException("peer 暂停发送");
                }
            }
        }

        private void WaitForUnchoke(TimeSpan timeout, CancellationToken token)
        {
            if (!RemoteChoking)
            {
                return;
            }
            SendMessage(2, new byte[0]);
            var deadline = DateTime.UtcNow + timeout;
            while (RemoteChoking)
            {
                token.ThrowIfCancellationRequested();
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException("等待 peer unchoke 超时");
                }
                var message = ReadMessage();
                if (message == null)
                {
                    throw new IOException("peer 断开");
                }
                if (message.Length == 0)
                {
                    continue;
                }
                HandleControlMessage(message);
            }
        }

        private void HandleControlMessage(byte[] message)
        {
            if (message.Length == 0)
            {
                return;
            }
            switch (message[0])
            {
                case 0:
                    RemoteChoking = true;
                    break;
                case 1:
                    RemoteChoking = false;
                    break;
                case 5:
                    var bits = new byte[message.Length - 1];
                    Buffer.BlockCopy(message, 1, bits, 0, bits.Length);
                    _bitfield = bits;
                    break;
                case 20:
                    if (message.Length > 1 && message[1] == 0)
                    {
                        var body = new byte[message.Length - 2];
                        Buffer.BlockCopy(message, 2, body, 0, body.Length);
                        ParseExtensionHandshake(body);
                    }
                    break;
            }
        }

        private void ParseExtensionHandshake(byte[] body)
        {
            try
            {
                var dictionary = Bencode.Decode(body) as Bencode.BDictionary;
                if (dictionary == null)
                {
                    return;
                }
                if (dictionary.TryGetValue("metadata_size", out var size))
                {
                    MetadataSize = Convert.ToInt64(size);
                }
                if (dictionary.TryGetValue("m", out var map) && map is Bencode.BDictionary extensions &&
                    extensions.TryGetValue("ut_metadata", out var id))
                {
                    RemoteMetadataId = Convert.ToInt32(id);
                }
            }
            catch
            {
                // 忽略非标准扩展握手
            }
        }

        private void SendMessage(byte id, byte[] payload)
        {
            var length = payload.Length + 1;
            var header = new byte[5];
            WriteInt32(header, 0, length);
            header[4] = id;
            lock (_sendLock)
            {
                _stream.Write(header, 0, header.Length);
                if (payload.Length > 0)
                {
                    _stream.Write(payload, 0, payload.Length);
                }
            }
        }

        private byte[] ReadMessage()
        {
            var header = ReadExact(4);
            if (header == null)
            {
                return null;
            }
            var length = ReadInt32(header, 0);
            if (length == 0)
            {
                return Array.Empty<byte>();
            }
            if (length < 0 || length > MaxMessageSize)
            {
                throw new InvalidDataException("peer 消息长度非法");
            }
            return ReadExact(length);
        }

        private byte[] ReadExact(int count)
        {
            var buffer = new byte[count];
            var offset = 0;
            while (offset < count)
            {
                var read = _stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    if (offset == 0)
                    {
                        return null;
                    }
                    throw new IOException("peer 连接提前结束");
                }
                offset += read;
            }
            return buffer;
        }

        private void WriteRaw(byte[] data)
        {
            _stream.Write(data, 0, data.Length);
        }

        private static byte[] Prepend(byte prefix, byte[] data)
        {
            var result = new byte[data.Length + 1];
            result[0] = prefix;
            Buffer.BlockCopy(data, 0, result, 1, data.Length);
            return result;
        }

        private static void WriteInt32(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)((value >> 24) & 0xFF);
            buffer[offset + 1] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 3] = (byte)(value & 0xFF);
        }

        private static int ReadInt32(byte[] buffer, int offset)
        {
            return (buffer[offset] << 24) | (buffer[offset + 1] << 16) |
                   (buffer[offset + 2] << 8) | buffer[offset + 3];
        }

        public void Dispose()
        {
            try
            {
                _stream?.Dispose();
            }
            catch
            {
            }
            try
            {
                _client?.Close();
            }
            catch
            {
            }
        }
    }
}
