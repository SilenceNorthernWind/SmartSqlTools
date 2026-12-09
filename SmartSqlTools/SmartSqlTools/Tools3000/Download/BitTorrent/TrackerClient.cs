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
    /// HTTP(S) 与 UDP(BEP 15) tracker 客户端，返回可连接的 peer 端点。
    /// </summary>
    public static class TrackerClient
    {
        private const long ProtocolId = 0x41727101980L;

        public static List<IPEndPoint> Announce(
            string trackerUrl,
            byte[] infoHash,
            byte[] peerId,
            long downloaded,
            long left,
            int port,
            TimeSpan timeout)
        {
            if (string.IsNullOrWhiteSpace(trackerUrl))
            {
                return new List<IPEndPoint>();
            }
            try
            {
                if (trackerUrl.StartsWith("udp://", StringComparison.OrdinalIgnoreCase))
                {
                    return AnnounceUdp(trackerUrl, infoHash, peerId, downloaded, left, port, timeout);
                }
                if (trackerUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    trackerUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    return AnnounceHttp(trackerUrl, infoHash, peerId, downloaded, left, port, timeout);
                }
            }
            catch
            {
                // 单个 tracker 失败不影响其它 tracker
            }
            return new List<IPEndPoint>();
        }

        private static List<IPEndPoint> AnnounceHttp(
            string trackerUrl, byte[] infoHash, byte[] peerId,
            long downloaded, long left, int port, TimeSpan timeout)
        {
            var builder = new StringBuilder(trackerUrl);
            builder.Append(trackerUrl.Contains("?") ? "&" : "?");
            builder.Append("info_hash=").Append(PercentEncode(infoHash));
            builder.Append("&peer_id=").Append(PercentEncode(peerId));
            builder.Append("&port=").Append(port);
            builder.Append("&uploaded=0");
            builder.Append("&downloaded=").Append(downloaded);
            builder.Append("&left=").Append(Math.Max(1, left));
            builder.Append("&compact=1&numwant=80&event=started");

            var request = (HttpWebRequest)WebRequest.Create(builder.ToString());
            request.UserAgent = "SmartSqlTools/1.0";
            request.Timeout = (int)timeout.TotalMilliseconds;
            request.ReadWriteTimeout = (int)timeout.TotalMilliseconds;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.Proxy = null;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                var dictionary = Bencode.Decode(memory.ToArray()) as Bencode.BDictionary;
                return dictionary == null ? new List<IPEndPoint>() : ParsePeers(dictionary);
            }
        }

        private static List<IPEndPoint> ParsePeers(Bencode.BDictionary response)
        {
            var peers = new List<IPEndPoint>();
            if (response.TryGetValue("peers", out var value))
            {
                if (value is byte[] compact)
                {
                    for (var i = 0; i + 6 <= compact.Length; i += 6)
                    {
                        var address = new IPAddress(new[]
                        {
                            compact[i], compact[i + 1], compact[i + 2], compact[i + 3]
                        });
                        var port = (compact[i + 4] << 8) | compact[i + 5];
                        if (port > 0)
                        {
                            peers.Add(new IPEndPoint(address, port));
                        }
                    }
                }
                else if (value is List<object> list)
                {
                    foreach (var item in list)
                    {
                        if (item is Bencode.BDictionary peer &&
                            peer.TryGetValue("ip", out var ip) && ip is byte[] ipBytes &&
                            peer.TryGetValue("port", out var portValue))
                        {
                            var port = Convert.ToInt32(portValue);
                            IPAddress address;
                            if (IPAddress.TryParse(Encoding.UTF8.GetString(ipBytes), out address) && port > 0)
                            {
                                peers.Add(new IPEndPoint(address, port));
                            }
                        }
                    }
                }
            }
            if (response.TryGetValue("peers6", out var value6) && value6 is byte[] compact6)
            {
                for (var i = 0; i + 18 <= compact6.Length; i += 18)
                {
                    var address = new IPAddress(compact6, i);
                    var port = (compact6[i + 16] << 8) | compact6[i + 17];
                    if (port > 0)
                    {
                        peers.Add(new IPEndPoint(address, port));
                    }
                }
            }
            return peers;
        }

        private static List<IPEndPoint> AnnounceUdp(
            string trackerUrl, byte[] infoHash, byte[] peerId,
            long downloaded, long left, int port, TimeSpan timeout)
        {
            var uri = new Uri(trackerUrl);
            using (var client = new UdpClient())
            {
                client.Client.ReceiveTimeout = (int)timeout.TotalMilliseconds;
                client.Connect(uri.Host, uri.Port);
                var transaction = RandomBytes(4);

                var connectRequest = new byte[16];
                WriteInt64(connectRequest, 0, ProtocolId);
                WriteInt32(connectRequest, 8, 0);
                Buffer.BlockCopy(transaction, 0, connectRequest, 12, 4);
                client.Send(connectRequest, connectRequest.Length);

                var remote = new IPEndPoint(IPAddress.Any, 0);
                var connectResponse = client.Receive(ref remote);
                if (connectResponse.Length < 16 ||
                    ReadInt32(connectResponse, 0) != 0 ||
                    ReadInt32(connectResponse, 12) != ReadInt32(transaction, 0))
                {
                    return new List<IPEndPoint>();
                }
                var connectionId = ReadInt64(connectResponse, 8);

                var announce = new byte[98];
                WriteInt64(announce, 0, connectionId);
                WriteInt32(announce, 8, 1);
                var announceTransaction = RandomBytes(4);
                Buffer.BlockCopy(announceTransaction, 0, announce, 12, 4);
                Buffer.BlockCopy(infoHash, 0, announce, 16, 20);
                Buffer.BlockCopy(peerId, 0, announce, 36, 20);
                WriteInt64(announce, 56, downloaded);
                WriteInt64(announce, 64, Math.Max(1, left));
                WriteInt64(announce, 72, 0);
                WriteInt32(announce, 80, 2); // started
                WriteInt32(announce, 84, 0);
                WriteInt32(announce, 88, new Random().Next());
                WriteInt32(announce, 92, -1);
                announce[96] = (byte)((port >> 8) & 0xFF);
                announce[97] = (byte)(port & 0xFF);
                client.Send(announce, announce.Length);

                var response = client.Receive(ref remote);
                if (response.Length < 20 ||
                    ReadInt32(response, 0) != 1 ||
                    ReadInt32(response, 4) != ReadInt32(announceTransaction, 0))
                {
                    return new List<IPEndPoint>();
                }
                var peers = new List<IPEndPoint>();
                for (var i = 20; i + 6 <= response.Length; i += 6)
                {
                    var address = new IPAddress(new[]
                    {
                        response[i], response[i + 1], response[i + 2], response[i + 3]
                    });
                    var peerPort = (response[i + 4] << 8) | response[i + 5];
                    if (peerPort > 0)
                    {
                        peers.Add(new IPEndPoint(address, peerPort));
                    }
                }
                return peers;
            }
        }

        public static string PercentEncode(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 3);
            foreach (var b in bytes)
            {
                if ((b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z') ||
                    (b >= '0' && b <= '9') || b == '-' || b == '.' || b == '_' || b == '~')
                {
                    builder.Append((char)b);
                }
                else
                {
                    builder.Append('%').Append(b.ToString("X2"));
                }
            }
            return builder.ToString();
        }

        private static byte[] RandomBytes(int length)
        {
            var bytes = new byte[length];
            using (var random = System.Security.Cryptography.RandomNumberGenerator.Create())
            {
                random.GetBytes(bytes);
            }
            return bytes;
        }

        private static void WriteInt32(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)((value >> 24) & 0xFF);
            buffer[offset + 1] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 3] = (byte)(value & 0xFF);
        }

        private static void WriteInt64(byte[] buffer, int offset, long value)
        {
            WriteInt32(buffer, offset, (int)((value >> 32) & 0xFFFFFFFF));
            WriteInt32(buffer, offset + 4, (int)(value & 0xFFFFFFFF));
        }

        private static int ReadInt32(byte[] buffer, int offset)
        {
            return (buffer[offset] << 24) | (buffer[offset + 1] << 16) |
                   (buffer[offset + 2] << 8) | buffer[offset + 3];
        }

        private static long ReadInt64(byte[] buffer, int offset)
        {
            return ((long)ReadInt32(buffer, offset) << 32) | (uint)ReadInt32(buffer, offset + 4);
        }
    }
}
