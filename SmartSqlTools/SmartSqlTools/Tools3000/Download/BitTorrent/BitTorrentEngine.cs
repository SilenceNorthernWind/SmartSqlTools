using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SmartSqlTools.Tools3000.Download.BitTorrent
{
    /// <summary>
    /// 磁力链接下载器：tracker 发现 peer、ut_metadata 拉取种子元数据、
    /// piece 校验与多 peer 并发下载。不实现 DHT / PEX / 上传 / 协议加密。
    /// </summary>
    public sealed class BitTorrentEngine : IDisposable
    {
        private static readonly string[] DefaultTrackers =
        {
            "udp://tracker.opentrackr.org:1337/announce",
            "udp://open.stealth.si:80/announce",
            "udp://tracker.torrent.eu.org:451/announce",
            "udp://exodus.desync.com:6969/announce",
            "udp://tracker.openbittorrent.com:6969/announce",
            "http://tracker.opentrackr.org:1337/announce"
        };

        private readonly MagnetLink _magnet;
        private readonly byte[] _infoHash;
        private readonly List<string> _trackers;
        private readonly byte[] _preloadedInfoBytes;
        private readonly string _displayName;
        private readonly string _savePath;
        private readonly byte[] _peerId;
        private readonly List<IPEndPoint> _knownPeers = new List<IPEndPoint>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private long _received;
        private long _total;
        private long _lastBytes;
        private long _lastTicks;
        private double _speed;

        public Action<long, long, double> Progress { get; set; }

        /// <summary>
        /// 是否在磁力自带 tracker 之外追加公共 tracker。测试时可关闭以只使用已知 peer。
        /// </summary>
        public bool UseDefaultTrackers { get; set; } = true;

        public BitTorrentEngine(string magnet, string savePath)
        {
            _magnet = MagnetLink.Parse(magnet);
            _infoHash = _magnet.InfoHash;
            _trackers = _magnet.Trackers;
            _displayName = _magnet.DisplayName;
            _savePath = savePath;
            _peerId = BuildPeerId();
        }

        /// <summary>
        /// 直接使用 .torrent 中的 info 字典启动，无需再从 peer 拉取元数据。
        /// </summary>
        public BitTorrentEngine(byte[] infoBytes, byte[] infoHash, IEnumerable<string> trackers, string savePath)
        {
            if (infoBytes == null || infoBytes.Length == 0)
            {
                throw new ArgumentException("种子 info 为空", nameof(infoBytes));
            }
            if (infoHash == null || infoHash.Length != 20)
            {
                throw new ArgumentException("info_hash 长度不正确", nameof(infoHash));
            }
            _preloadedInfoBytes = infoBytes;
            _infoHash = infoHash;
            _trackers = trackers == null ? new List<string>() : new List<string>(trackers);
            var metadata = TorrentMetadata.FromInfoBytes(infoBytes);
            _displayName = metadata.Name;
            _savePath = savePath;
            _peerId = BuildPeerId();
        }

        public MagnetLink Magnet => _magnet;

        /// <summary>
        /// 磁力 dn 或种子 info.name，用于修正保存文件名。
        /// </summary>
        public string DisplayName => _displayName;

        public void AddKnownPeer(IPEndPoint endPoint)
        {
            if (endPoint != null)
            {
                lock (_knownPeers)
                {
                    _knownPeers.Add(endPoint);
                }
            }
        }

        public void Cancel()
        {
            try
            {
                _cts.Cancel();
            }
            catch
            {
            }
        }

        public string Run()
        {
            var token = _cts.Token;
            _lastTicks = Stopwatch.GetTimestamp();
            var peers = DiscoverPeers(token);
            if (peers.Count == 0)
            {
                throw new IOException("未从 tracker 获取到 peer；请检查网络、tracker 是否可用，或磁力链接是否包含有效 tracker。");
            }

            var sessions = new List<PeerSession>();
            byte[] metadataBytes = _preloadedInfoBytes;
            try
            {
                if (metadataBytes == null)
                {
                    foreach (var endPoint in peers.Take(60))
                    {
                        token.ThrowIfCancellationRequested();
                        var session = new PeerSession(endPoint, _infoHash, _peerId);
                        try
                        {
                            session.Connect(TimeSpan.FromSeconds(8));
                            session.Handshake(TimeSpan.FromSeconds(12));
                            var infoBytes = session.FetchMetadata(TimeSpan.FromSeconds(90));
                            metadataBytes = infoBytes;
                            sessions.Add(session);
                            break;
                        }
                        catch
                        {
                            session.Dispose();
                        }
                    }
                }
                else
                {
                    // .torrent 已带元数据，直接建立下载连接。
                    foreach (var endPoint in peers.Take(30))
                    {
                        token.ThrowIfCancellationRequested();
                        var session = new PeerSession(endPoint, _infoHash, _peerId);
                        try
                        {
                            session.Connect(TimeSpan.FromSeconds(6));
                            session.Handshake(TimeSpan.FromSeconds(8));
                            sessions.Add(session);
                            if (sessions.Count >= 4)
                            {
                                break;
                            }
                        }
                        catch
                        {
                            session.Dispose();
                        }
                    }
                }

                if (metadataBytes == null)
                {
                    throw new IOException("未从 peer 获取到种子元数据；该磁力链接可能已无做种者，或 tracker 返回的 peer 均不可用。");
                }

                var metadata = TorrentMetadata.FromInfoBytes(metadataBytes);
                if (!TorrentMetadata.HashEquals(metadata.InfoHash, _infoHash))
                {
                    throw new InvalidDataException("种子元数据 info_hash 与链接不一致");
                }

                // 元数据 peer 之外再补充几个连接，提升并发
                if (sessions.Count < 4)
                {
                    foreach (var endPoint in peers.Take(30))
                    {
                        if (sessions.Any(s => s.EndPoint.Equals(endPoint)))
                        {
                            continue;
                        }
                        var extra = new PeerSession(endPoint, _infoHash, _peerId);
                        try
                        {
                            extra.Connect(TimeSpan.FromSeconds(6));
                            extra.Handshake(TimeSpan.FromSeconds(8));
                            sessions.Add(extra);
                            if (sessions.Count >= 4)
                            {
                                break;
                            }
                        }
                        catch
                        {
                            extra.Dispose();
                        }
                    }
                }

                if (sessions.Count == 0)
                {
                    throw new IOException("未建立可用的 peer 连接");
                }

                _total = metadata.TotalLength;
                using (var storage = new TorrentStorage(metadata, _savePath))
                {
                    var done = storage.VerifyExisting(size => Report(Interlocked.Add(ref _received, size)));
                    var queue = new ConcurrentQueue<int>();
                    var attempts = new ConcurrentDictionary<int, int>();
                    var failed = new ConcurrentDictionary<int, bool>();
                    var remaining = new int[1];
                    for (var i = 0; i < metadata.PieceCount; i++)
                    {
                        if (done[i])
                        {
                            continue;
                        }
                        queue.Enqueue(i);
                        remaining[0]++;
                    }

                    if (remaining[0] > 0)
                    {
                        var workerCount = Math.Min(sessions.Count, 4);
                        var workers = new Task[workerCount];
                        for (var i = 0; i < workerCount; i++)
                        {
                            var session = sessions[i];
                            workers[i] = Task.Run(() =>
                                DownloadWorker(session, metadata, storage, queue, attempts, failed, remaining, token));
                        }
                        Task.WaitAll(workers, token);
                    }

                    token.ThrowIfCancellationRequested();
                    if (!failed.IsEmpty)
                    {
                        throw new IOException("有 " + failed.Count + " 个 piece 下载失败，请重试或更换磁力链接");
                    }
                    if (remaining[0] > 0)
                    {
                        throw new IOException("peer 连接中断，仍有 " + remaining[0] + " 个 piece 未完成");
                    }
                    ReportCore(Interlocked.Read(ref _received), true);
                    storage.Complete();
                    return storage.ResultPath;
                }
            }
            finally
            {
                foreach (var session in sessions)
                {
                    session.Dispose();
                }
            }
        }

        private void DownloadWorker(
            PeerSession session,
            TorrentMetadata metadata,
            TorrentStorage storage,
            ConcurrentQueue<int> queue,
            ConcurrentDictionary<int, int> attempts,
            ConcurrentDictionary<int, bool> failed,
            int[] remaining,
            CancellationToken token)
        {
            while (!token.IsCancellationRequested && Volatile.Read(ref remaining[0]) > 0)
            {
                int index;
                if (!queue.TryDequeue(out index))
                {
                    Thread.Sleep(50);
                    continue;
                }
                try
                {
                    if (!session.HasPiece(index))
                    {
                        throw new IOException("peer 未持有该 piece");
                    }
                    var data = session.DownloadPiece(metadata, index, TimeSpan.FromSeconds(45), token);
                    storage.WritePiece(index, data);
                    Interlocked.Decrement(ref remaining[0]);
                    Report(Interlocked.Add(ref _received, data.Length));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    var count = attempts.AddOrUpdate(index, 1, (key, value) => value + 1);
                    if (count < 12)
                    {
                        queue.Enqueue(index);
                    }
                    else
                    {
                        failed[index] = true;
                        Interlocked.Decrement(ref remaining[0]);
                    }
                }
            }
        }

        private List<IPEndPoint> DiscoverPeers(CancellationToken token)
        {
            var trackers = new List<string>(_trackers);
            if (UseDefaultTrackers)
            {
                foreach (var tracker in DefaultTrackers)
                {
                    if (!trackers.Contains(tracker))
                    {
                        trackers.Add(tracker);
                    }
                }
            }

            var result = new List<IPEndPoint>();
            var port = 6881 + new Random().Next(0, 100);
            foreach (var tracker in trackers)
            {
                token.ThrowIfCancellationRequested();
                var found = TrackerClient.Announce(
                    tracker, _infoHash, _peerId, 0, 1, port, TimeSpan.FromSeconds(6));
                foreach (var peer in found)
                {
                    if (!result.Any(p => p.Equals(peer)))
                    {
                        result.Add(peer);
                    }
                }
                if (result.Count >= 120)
                {
                    break;
                }
            }

            lock (_knownPeers)
            {
                foreach (var peer in _knownPeers)
                {
                    if (!result.Any(p => p.Equals(peer)))
                    {
                        result.Add(peer);
                    }
                }
            }
            return result;
        }

        private void Report(long received, bool force = false)
        {
            ReportCore(received, force);
        }

        private void ReportCore(long received, bool force)
        {
            var now = Stopwatch.GetTimestamp();
            var elapsed = (now - _lastTicks) / (double)Stopwatch.Frequency;
            if (!force && elapsed < 0.5)
            {
                return;
            }
            if (_lastTicks > 0 && elapsed > 0)
            {
                _speed = (received - _lastBytes) / elapsed;
            }
            _lastBytes = received;
            _lastTicks = now;
            Progress?.Invoke(received, _total, _speed);
        }

        private static byte[] BuildPeerId()
        {
            const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
            var random = new Random();
            var builder = new StringBuilder("-ST3000-");
            for (var i = 0; i < 12; i++)
            {
                builder.Append(alphabet[random.Next(alphabet.Length)]);
            }
            return Encoding.ASCII.GetBytes(builder.ToString());
        }

        public void Dispose()
        {
            Cancel();
        }
    }
}
