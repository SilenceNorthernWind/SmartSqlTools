using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using SmartSqlTools.Tools3000.Download.BitTorrent;

namespace SmartSqlTools.Tools3000.Download
{
    public sealed class DownloadProgressEventArgs : EventArgs
    {
        public long Received { get; set; }
        public long Total { get; set; }
        public double BytesPerSecond { get; set; }
    }

    public sealed class DownloadCompletedEventArgs : EventArgs
    {
        public bool Success { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// 统一下载器：HTTP(S) 多线程分段 + 断点续传，FTP 断点续传，
    /// magnet 与 .torrent 走内置 BitTorrent 引擎（tracker + ut_metadata + piece 校验）。
    /// </summary>
    public sealed class DownloadEngine : IDisposable
    {
        private const int BufferSize = 81920;
        private const long SegmentThreshold = 4L * 1024 * 1024;
        private readonly DownloadTask _task;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly object _reportLock = new object();
        private Task _worker;
        private long _received;
        private long _total;
        private long _lastReportedBytes;
        private long _lastReportTicks;
        private double _lastSpeed;

        public event EventHandler<DownloadProgressEventArgs> ProgressChanged;
        public event EventHandler<DownloadCompletedEventArgs> Completed;

        static DownloadEngine()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch
            {
            }
        }

        public DownloadEngine(DownloadTask task)
        {
            _task = task ?? throw new ArgumentNullException(nameof(task));
        }

        public bool IsRunning => _worker != null && !_worker.IsCompleted;

        public void Start()
        {
            if (IsRunning)
            {
                return;
            }
            _worker = Task.Run(() => Run(_cts.Token));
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

        public void Dispose()
        {
            Cancel();
        }

        private void Run(CancellationToken token)
        {
            try
            {
                var url = (_task.Url ?? string.Empty).Trim();
                if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                {
                    RunBitTorrent(url, token);
                    _task.Complete();
                    Completed?.Invoke(this, new DownloadCompletedEventArgs { Success = true, Message = "BT 下载完成" });
                    return;
                }

                string torrentPath;
                if (TryGetLocalTorrent(url, out torrentPath))
                {
                    RunTorrentFile(torrentPath, token);
                    _task.Complete();
                    Completed?.Invoke(this, new DownloadCompletedEventArgs { Success = true, Message = "BT 下载完成" });
                    return;
                }

                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
                {
                    throw new InvalidOperationException("仅支持 http(s)/ftp 直链、magnet 磁力链接与 .torrent 种子文件。");
                }
                if (uri.Scheme == Uri.UriSchemeFtp)
                {
                    RunFtp(uri, token);
                    _task.Complete();
                    Completed?.Invoke(this, new DownloadCompletedEventArgs { Success = true, Message = "FTP 下载完成" });
                    return;
                }
                if ((uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                    uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                {
                    RunTorrentFromUrl(url, token);
                    _task.Complete();
                    Completed?.Invoke(this, new DownloadCompletedEventArgs { Success = true, Message = "BT 下载完成" });
                    return;
                }
                if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                {
                    throw new InvalidOperationException("仅支持 http(s)/ftp 直链、magnet 磁力链接与 .torrent 种子文件。");
                }

                var dir = Path.GetDirectoryName(_task.SavePath);
                if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var probe = Probe(url, token);
                _total = probe.Total;
                _received = 0;
                _lastReportedBytes = 0;
                _lastReportTicks = Stopwatch.GetTimestamp();
                _task.BeginRun(_total);

                if (probe.SupportsRange && probe.Total >= SegmentThreshold)
                {
                    DownloadSegmented(url, probe.Total, token);
                }
                else
                {
                    DownloadSingle(url, probe, token);
                }

                token.ThrowIfCancellationRequested();
                Report(force: true);
                _task.Complete();
                Completed?.Invoke(this, new DownloadCompletedEventArgs { Success = true, Message = "下载完成" });
            }
            catch (OperationCanceledException)
            {
                _task.Cancel();
                Completed?.Invoke(this, new DownloadCompletedEventArgs { Success = false, Message = "已暂停" });
            }
            catch (Exception ex)
            {
                var message = Unwrap(ex).Message;
                _task.Fail(message);
                Completed?.Invoke(this, new DownloadCompletedEventArgs { Success = false, Message = message });
            }
        }

        private void RunBitTorrent(string magnet, CancellationToken token)
        {
            EnsureSaveDirectory();
            var link = BitTorrent.MagnetLink.Parse(magnet);
            PrepareTorrentSavePath(link.DisplayName);

            _task.BeginRun(0);
            using (var engine = new BitTorrentEngine(magnet, _task.SavePath))
            using (token.Register(engine.Cancel))
            {
                AttachTorrentProgress(engine);
                var path = engine.Run();
                _task.SavePath = path;
                _task.FileName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
        }

        private void RunTorrentFile(string path, CancellationToken token)
        {
            var document = BitTorrent.TorrentDocument.Load(path);
            RunTorrentDocument(document, token);
        }

        private void RunTorrentFromUrl(string url, CancellationToken token)
        {
            EnsureSaveDirectory();
            _task.BeginRun(0);
            byte[] data;
            var request = CreateRequest(url);
            request.Timeout = 60000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var memory = new System.IO.MemoryStream())
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    memory.Write(buffer, 0, read);
                    if (memory.Length > 32L * 1024 * 1024)
                    {
                        throw new InvalidDataException("种子文件过大");
                    }
                }
                data = memory.ToArray();
            }

            var document = BitTorrent.TorrentDocument.FromBytes(data);
            RunTorrentDocument(document, token);
        }

        private void RunTorrentDocument(BitTorrent.TorrentDocument document, CancellationToken token)
        {
            EnsureSaveDirectory();
            PrepareTorrentSavePath(document.Name);
            _task.BeginRun(0);
            using (var engine = new BitTorrentEngine(document.InfoBytes, document.InfoHash, document.Trackers, _task.SavePath))
            using (token.Register(engine.Cancel))
            {
                AttachTorrentProgress(engine);
                var path = engine.Run();
                _task.SavePath = path;
                _task.FileName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
        }

        private void AttachTorrentProgress(BitTorrentEngine engine)
        {
            engine.Progress += (received, total, speed) =>
            {
                Interlocked.Exchange(ref _total, total);
                Interlocked.Exchange(ref _received, received);
                _task.UpdateProgress(received, total, speed);
                ProgressChanged?.Invoke(this, new DownloadProgressEventArgs
                {
                    Received = received,
                    Total = total,
                    BytesPerSecond = speed
                });
            };
        }

        private void EnsureSaveDirectory()
        {
            if (string.IsNullOrWhiteSpace(_task.SavePath))
            {
                throw new InvalidOperationException("请先选择保存位置");
            }
            var directory = Path.GetDirectoryName(_task.SavePath);
            if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        private void PrepareTorrentSavePath(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }
            var directory = Path.GetDirectoryName(_task.SavePath);
            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }
            var safe = SanitizeFileName(name);
            var candidate = Path.Combine(directory, safe);
            _task.SavePath = candidate;
            _task.FileName = safe;
        }

        private static string SanitizeFileName(string name)
        {
            name = (name ?? string.Empty).Trim();
            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }
            name = name.TrimEnd('.', ' ');
            return string.IsNullOrWhiteSpace(name) ? "torrent" : name;
        }

        private static bool TryGetLocalTorrent(string url, out string path)
        {
            path = null;
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }
            if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (Uri.TryCreate(url, UriKind.Absolute, out uri))
                {
                    path = uri.LocalPath;
                }
            }
            else if (File.Exists(url))
            {
                path = url;
            }
            return !string.IsNullOrWhiteSpace(path) &&
                   path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) &&
                   File.Exists(path);
        }

        private static Exception Unwrap(Exception ex)
        {
            var aggregate = ex as AggregateException;
            if (aggregate != null && aggregate.InnerExceptions.Count > 0)
            {
                return aggregate.InnerExceptions[0];
            }
            return ex;
        }

        #region 探测

        private sealed class ProbeResult
        {
            public long Total;
            public bool SupportsRange;
        }

        private ProbeResult Probe(string url, CancellationToken token)
        {
            long total = -1;
            var supportsRange = false;

            try
            {
                var head = CreateRequest(url);
                head.Method = "HEAD";
                using (var response = (HttpWebResponse)head.GetResponse())
                {
                    total = response.ContentLength;
                    var acceptRanges = response.Headers["Accept-Ranges"];
                    supportsRange = !string.IsNullOrEmpty(acceptRanges) &&
                                    acceptRanges.IndexOf("bytes", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                // HEAD 不被支持时继续用 Range 探测
            }

            if (total <= 0 || !supportsRange)
            {
                try
                {
                    var request = CreateRequest(url);
                    request.AddRange(0, 0);
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if (response.StatusCode == HttpStatusCode.PartialContent)
                        {
                            total = ParseContentRangeTotal(response.Headers["Content-Range"]);
                            supportsRange = total > 0;
                        }
                        else if (total <= 0)
                        {
                            total = response.ContentLength;
                        }
                    }
                }
                catch
                {
                }
            }

            token.ThrowIfCancellationRequested();
            return new ProbeResult { Total = total, SupportsRange = supportsRange };
        }

        private static long ParseContentRangeTotal(string contentRange)
        {
            // bytes 0-0/12345
            if (string.IsNullOrWhiteSpace(contentRange))
            {
                return -1;
            }
            var slash = contentRange.LastIndexOf('/');
            if (slash < 0 || slash == contentRange.Length - 1)
            {
                return -1;
            }
            long value;
            return long.TryParse(contentRange.Substring(slash + 1), out value) ? value : -1;
        }

        #endregion

        #region 下载

        private void DownloadSingle(string url, ProbeResult probe, CancellationToken token)
        {
            var partPath = _task.SavePath + ".part";
            long existing = 0;
            if (probe.SupportsRange && probe.Total > 0 && File.Exists(partPath))
            {
                existing = new FileInfo(partPath).Length;
                if (existing >= probe.Total)
                {
                    existing = 0;
                    File.Delete(partPath);
                }
            }
            else if (File.Exists(partPath))
            {
                File.Delete(partPath);
            }

            var request = CreateRequest(url);
            if (existing > 0)
            {
                request.AddRange(existing);
            }
            using (token.Register(() =>
            {
                try
                {
                    request.Abort();
                }
                catch
                {
                }
            }))
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            {
                if (existing > 0 && response.StatusCode != HttpStatusCode.PartialContent)
                {
                    // 服务器忽略了 Range，只能从头重新下载
                    existing = 0;
                    try
                    {
                        File.Delete(partPath);
                    }
                    catch
                    {
                    }
                }
                using (var file = new FileStream(
                           partPath,
                           existing > 0 ? FileMode.Append : FileMode.Create,
                           FileAccess.Write,
                           FileShare.None,
                           BufferSize,
                           false))
                {
                    Interlocked.Add(ref _received, existing);
                    CopyStream(stream, file, token);
                }
            }

            if (File.Exists(_task.SavePath))
            {
                File.Delete(_task.SavePath);
            }
            File.Move(partPath, _task.SavePath);
        }

        private void DownloadSegmented(string url, long total, CancellationToken token)
        {
            var segments = (int)Math.Min(8, Math.Max(1, total / SegmentThreshold));
            if (segments <= 1)
            {
                DownloadSingle(url, new ProbeResult { Total = total, SupportsRange = true }, token);
                return;
            }

            var length = total / segments;
            var partPaths = new string[segments];
            var tasks = new List<Task>(segments);
            for (var i = 0; i < segments; i++)
            {
                var start = i * length;
                var end = i == segments - 1 ? total - 1 : (start + length - 1);
                var path = _task.SavePath + "." + i + ".part";
                partPaths[i] = path;
                var s = start;
                var e = end;
                var p = path;
                tasks.Add(Task.Run(() => DownloadSegment(url, s, e, p, token), token));
            }

            Task.WaitAll(tasks.ToArray(), token);
            token.ThrowIfCancellationRequested();

            if (File.Exists(_task.SavePath))
            {
                File.Delete(_task.SavePath);
            }
            using (var target = new FileStream(_task.SavePath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, false))
            {
                foreach (var part in partPaths)
                {
                    using (var source = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, false))
                    {
                        source.CopyTo(target, BufferSize);
                    }
                }
            }
            foreach (var part in partPaths)
            {
                try
                {
                    File.Delete(part);
                }
                catch
                {
                }
            }
        }

        private void DownloadSegment(string url, long start, long end, string partPath, CancellationToken token)
        {
            var expected = end - start + 1;
            long existing = 0;
            if (File.Exists(partPath))
            {
                existing = new FileInfo(partPath).Length;
                if (existing >= expected)
                {
                    Interlocked.Add(ref _received, expected);
                    return;
                }
            }

            var from = start + existing;
            var request = CreateRequest(url);
            request.AddRange(from, end);
            using (token.Register(() =>
            {
                try
                {
                    request.Abort();
                }
                catch
                {
                }
            }))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new IOException("服务器未按 Range 返回分段数据，无法继续分段下载。");
                }
                using (var stream = response.GetResponseStream())
                using (var file = new FileStream(
                           partPath,
                           existing > 0 ? FileMode.Append : FileMode.Create,
                           FileAccess.Write,
                           FileShare.None,
                           BufferSize,
                           false))
                {
                    Interlocked.Add(ref _received, existing);
                    CopyStream(stream, file, token);
                }
            }
        }

        /// <summary>
        /// FTP 下载：GetFileSize 探测大小，.part 断点续传（ContentOffset），匿名或 URL 内嵌账号密码。
        /// </summary>
        private void RunFtp(Uri uri, CancellationToken token)
        {
            EnsureSaveDirectory();
            var partPath = _task.SavePath + ".part";
            long total = -1;
            try
            {
                var sizeRequest = CreateFtpRequest(uri, WebRequestMethods.Ftp.GetFileSize);
                using (var response = (FtpWebResponse)sizeRequest.GetResponse())
                {
                    total = response.ContentLength;
                }
            }
            catch
            {
                // 服务器不支持 SIZE 时按未知长度处理
            }

            long existing = 0;
            if (total > 0 && File.Exists(partPath))
            {
                existing = new FileInfo(partPath).Length;
                if (existing >= total)
                {
                    existing = 0;
                    try
                    {
                        File.Delete(partPath);
                    }
                    catch
                    {
                    }
                }
            }
            else if (File.Exists(partPath))
            {
                existing = 0;
                try
                {
                    File.Delete(partPath);
                }
                catch
                {
                }
            }

            Interlocked.Exchange(ref _received, existing);
            Interlocked.Exchange(ref _total, total);
            _lastReportedBytes = existing;
            _lastReportTicks = Stopwatch.GetTimestamp();
            _task.BeginRun(total);

            DownloadFtpToPart(uri, partPath, existing, restarted: false, token: token);

            token.ThrowIfCancellationRequested();
            Report(force: true);
            if (File.Exists(_task.SavePath))
            {
                File.Delete(_task.SavePath);
            }
            File.Move(partPath, _task.SavePath);
        }

        private void DownloadFtpToPart(Uri uri, string partPath, long existing, bool restarted, CancellationToken token)
        {
            var request = CreateFtpRequest(uri, WebRequestMethods.Ftp.DownloadFile);
            if (existing > 0)
            {
                request.ContentOffset = existing;
            }

            try
            {
                using (var response = (FtpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                using (var file = new FileStream(
                           partPath,
                           existing > 0 ? FileMode.Append : FileMode.Create,
                           FileAccess.Write,
                           FileShare.None,
                           BufferSize,
                           false))
                {
                    CopyStream(stream, file, token);
                }
            }
            catch (Exception) when (existing > 0 && !restarted)
            {
                // 部分 FTP 服务器不支持 REST，退回从头下载
                try
                {
                    File.Delete(partPath);
                }
                catch
                {
                }
                Interlocked.Exchange(ref _received, 0);
                _lastReportedBytes = 0;
                DownloadFtpToPart(uri, partPath, 0, restarted: true, token: token);
            }
        }

        private static FtpWebRequest CreateFtpRequest(Uri uri, string method)
        {
            var request = (FtpWebRequest)WebRequest.Create(uri);
            request.Method = method;
            request.UseBinary = true;
            request.UsePassive = true;
            request.KeepAlive = false;
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.Proxy = null;
            if (!string.IsNullOrWhiteSpace(uri.UserInfo))
            {
                var parts = uri.UserInfo.Split(new[] { ':' }, 2);
                var user = Uri.UnescapeDataString(parts[0]);
                var password = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
                request.Credentials = new NetworkCredential(user, password);
            }
            else
            {
                // FtpWebRequest 明确不支持 DefaultNetworkCredentials / DefaultCredentials，
                // 未在 URL 中写账号时按匿名 FTP 处理。
                request.Credentials = new NetworkCredential("anonymous", "anonymous@");
            }
            return request;
        }

        private void CopyStream(Stream source, Stream target, CancellationToken token)
        {
            var buffer = new byte[BufferSize];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = source.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }
                target.Write(buffer, 0, read);
                Interlocked.Add(ref _received, read);
                Report(false);
            }
        }

        private void Report(bool force)
        {
            var total = Interlocked.Read(ref _total);
            var received = Interlocked.Read(ref _received);
            var now = Stopwatch.GetTimestamp();
            lock (_reportLock)
            {
                var elapsed = (now - _lastReportTicks) / (double)Stopwatch.Frequency;
                if (!force && elapsed < 0.3)
                {
                    return;
                }
                if (elapsed > 0)
                {
                    _lastSpeed = (received - _lastReportedBytes) / elapsed;
                }
                _lastReportedBytes = received;
                _lastReportTicks = now;
            }
            _task.UpdateProgress(received, total, _lastSpeed);
            ProgressChanged?.Invoke(this, new DownloadProgressEventArgs
            {
                Received = received,
                Total = total,
                BytesPerSecond = _lastSpeed
            });
        }

        private static HttpWebRequest CreateRequest(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "SmartSqlTools/1.0 (+https://gitee.com/smart-sql/SmartSqlT)";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.AllowAutoRedirect = true;
            request.KeepAlive = true;
            request.Proxy = null;
            return request;
        }

        #endregion
    }
}
