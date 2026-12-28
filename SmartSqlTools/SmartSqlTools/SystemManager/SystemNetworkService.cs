using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SmartSqlTools.SystemManager
{
    /// <summary>网络诊断：Ping、Traceroute、DNS、网卡、Hosts、测速与修复。</summary>
    public static class NetworkTools
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SmartSqlTools/1.0 NetworkTools");
            return client;
        }

        public static string HostsPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    @"System32\drivers\etc\hosts");
            }
        }

        public static List<NetworkAdapterInfo> GetAdapters()
        {
            var list = new List<NetworkAdapterInfo>();
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var properties = adapter.GetIPProperties();
                    var addresses = properties.UnicastAddresses
                        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork
                            || (a.Address.AddressFamily == AddressFamily.InterNetworkV6
                                && !a.Address.IsIPv6LinkLocal))
                        .Select(a => a.Address.ToString())
                        .ToList();
                    var gateways = properties.GatewayAddresses
                        .Select(g => g.Address.ToString()).Where(a => a != "0.0.0.0").ToList();
                    var dns = properties.DnsAddresses.Select(a => a.ToString()).ToList();
                    list.Add(new NetworkAdapterInfo
                    {
                        Name = adapter.Name,
                        Description = adapter.Description,
                        Type = AdapterTypeText(adapter.NetworkInterfaceType),
                        Status = adapter.OperationalStatus == OperationalStatus.Up ? "已连接" : "未连接",
                        SpeedBitsPerSecond = SafeSpeed(adapter),
                        SpeedText = FormatSpeed(SafeSpeed(adapter)),
                        Addresses = string.Join("，", addresses),
                        Gateway = string.Join("，", gateways),
                        Dns = string.Join("，", dns),
                        DhcpEnabled = properties.DhcpServerAddresses.Count > 0
                    });
                }
            }
            catch
            {
            }
            return list.OrderBy(a => a.Status == "已连接" ? 0 : 1)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static long SafeSpeed(NetworkInterface adapter)
        {
            try { return adapter.Speed; } catch { return 0; }
        }

        private static string FormatSpeed(long bits)
        {
            if (bits <= 0) return "未知";
            if (bits >= 1000000000) return (bits / 1000000000.0).ToString("0.0") + " Gbps";
            if (bits >= 1000000) return (bits / 1000000.0).ToString("0.0") + " Mbps";
            if (bits >= 1000) return (bits / 1000.0).ToString("0.0") + " Kbps";
            return bits + " bps";
        }

        private static string AdapterTypeText(NetworkInterfaceType type)
        {
            switch (type)
            {
                case NetworkInterfaceType.Wireless80211: return "无线";
                case NetworkInterfaceType.Ethernet:
                case NetworkInterfaceType.GigabitEthernet:
                case NetworkInterfaceType.FastEthernetT:
                    return "以太网";
                case NetworkInterfaceType.Ppp: return "拨号";
                case NetworkInterfaceType.Tunnel: return "隧道";
                default: return type.ToString();
            }
        }

        public static Task<PingSummary> PingAsync(string host, int count, CancellationToken token)
        {
            return Task.Run(() =>
            {
                var summary = new PingSummary { Host = host, Sent = 0, Received = 0 };
                if (string.IsNullOrWhiteSpace(host))
                {
                    summary.Error = "请输入主机名或 IP。";
                    return summary;
                }
                count = Math.Max(1, Math.Min(20, count));
                try
                {
                    var addresses = Dns.GetHostAddresses(host);
                    var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                        ?? addresses.FirstOrDefault();
                    summary.Address = address == null ? string.Empty : address.ToString();
                }
                catch (Exception ex)
                {
                    summary.Error = "无法解析主机：" + ex.Message;
                    return summary;
                }

                long min = long.MaxValue;
                long max = 0;
                var total = 0L;
                using (var ping = new Ping())
                {
                    for (var i = 1; i <= count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        summary.Sent++;
                        var round = new PingRound { Sequence = i, Address = summary.Address };
                        try
                        {
                            var reply = ping.Send(host, 3000, new byte[32]);
                            if (reply != null && reply.Status == IPStatus.Success)
                            {
                                round.Status = "成功";
                                round.RoundtripMs = reply.RoundtripTime;
                                round.Ttl = reply.Options != null ? reply.Options.Ttl : 0;
                                summary.Received++;
                                total += reply.RoundtripTime;
                                min = Math.Min(min, reply.RoundtripTime);
                                max = Math.Max(max, reply.RoundtripTime);
                            }
                            else
                            {
                                round.Status = reply == null ? "无响应" : reply.Status.ToString();
                            }
                        }
                        catch (Exception ex)
                        {
                            round.Status = ex.Message;
                        }
                        summary.Rounds.Add(round);
                        if (i < count)
                        {
                            if (token.WaitHandle.WaitOne(300)) token.ThrowIfCancellationRequested();
                        }
                    }
                }
                summary.Lost = summary.Sent - summary.Received;
                summary.MinMs = summary.Received > 0 ? min : 0;
                summary.MaxMs = summary.Received > 0 ? max : 0;
                summary.AvgMs = summary.Received > 0 ? (double)total / summary.Received : 0;
                return summary;
            }, token);
        }

        public static Task<List<TracerouteHop>> TracerouteAsync(string host, int maxHops,
            CancellationToken token)
        {
            return Task.Run(() =>
            {
                var hops = new List<TracerouteHop>();
                if (string.IsNullOrWhiteSpace(host)) return hops;
                maxHops = Math.Max(1, Math.Min(64, maxHops));
                var exe = Path.Combine(Environment.SystemDirectory, "tracert.exe");
                var arguments = "-d -w 1000 -h " + maxHops + " " + Quote(host);
                var result = ShellRunner.Run(exe, arguments, 180000, null, token);
                var ipRegex = new Regex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled);
                var timeRegex = new Regex(@"(\d+)\s*ms", RegexOptions.Compiled | RegexOptions.IgnoreCase);
                foreach (var raw in (result.StandardOutput ?? string.Empty)
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var line = raw.Trim();
                    var match = Regex.Match(line, @"^(\d+)\s+(.*)$");
                    if (!match.Success) continue;
                    int hopNumber;
                    if (!int.TryParse(match.Groups[1].Value, out hopNumber)) continue;
                    var rest = match.Groups[2].Value;
                    var hop = new TracerouteHop { Hop = hopNumber };
                    var ip = ipRegex.Match(rest);
                    if (ip.Success) hop.Address = ip.Value;
                    var times = timeRegex.Matches(rest);
                    if (times.Count > 0) hop.Time1 = times[0].Groups[1].Value + " ms";
                    if (times.Count > 1) hop.Time2 = times[1].Groups[1].Value + " ms";
                    if (times.Count > 2) hop.Time3 = times[2].Groups[1].Value + " ms";
                    hop.TimedOut = string.IsNullOrEmpty(hop.Address) && rest.Trim().All(c => c == '*' || c == ' ');
                    if (!string.IsNullOrEmpty(hop.Address)) hop.Host = hop.Address;
                    hops.Add(hop);
                }
                return hops;
            }, token);
        }

        private static string Quote(string text)
        {
            return "\"" + (text ?? string.Empty).Replace("\"", string.Empty) + "\"";
        }

        public static DnsLookupResult Lookup(string host)
        {
            var result = new DnsLookupResult { Host = host };
            if (string.IsNullOrWhiteSpace(host))
            {
                result.Error = "请输入域名或 IP。";
                return result;
            }
            try
            {
                IPAddress ip;
                if (IPAddress.TryParse(host, out ip))
                {
                    result.Addresses.Add(ip.ToString());
                    try { result.Reverse = Dns.GetHostEntry(ip).HostName; }
                    catch { result.Reverse = "没有反向解析记录"; }
                    return result;
                }
                var addresses = Dns.GetHostAddresses(host);
                foreach (var address in addresses)
                {
                    result.Addresses.Add(address.ToString());
                }
                if (addresses.Length == 0) result.Error = "没有解析结果。";
                else
                {
                    try { result.Reverse = Dns.GetHostEntry(addresses[0]).HostName; }
                    catch { result.Reverse = ""; }
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            return result;
        }

        public static List<HostsEntry> ReadHosts()
        {
            var list = new List<HostsEntry>();
            try
            {
                if (!File.Exists(HostsPath)) return list;
                var lines = File.ReadAllLines(HostsPath, Encoding.Default);
                for (var i = 0; i < lines.Length; i++)
                {
                    var raw = lines[i];
                    var trimmed = raw.Trim();
                    if (trimmed.Length == 0) continue;
                    var comment = string.Empty;
                    var content = trimmed;
                    var hash = trimmed.IndexOf('#');
                    if (hash >= 0)
                    {
                        comment = trimmed.Substring(hash);
                        content = trimmed.Substring(0, hash).Trim();
                    }
                    if (content.Length == 0)
                    {
                        list.Add(new HostsEntry
                        {
                            LineNumber = i + 1, Raw = raw, Comment = comment,
                            Address = string.Empty, HostName = string.Empty
                        });
                        continue;
                    }
                    var parts = content.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) continue;
                    for (var p = 1; p < parts.Length; p++)
                    {
                        list.Add(new HostsEntry
                        {
                            LineNumber = i + 1,
                            Address = parts[0],
                            HostName = parts[p],
                            Comment = comment,
                            Raw = raw
                        });
                    }
                }
            }
            catch
            {
            }
            return list;
        }

        /// <summary>注释/恢复一条 hosts 记录。行号可能变化，因此优先精确匹配原始行。</summary>
        public static bool SetHostsEntryEnabled(HostsEntry entry, bool enabled, out string error)
        {
            error = string.Empty;
            if (entry == null || string.IsNullOrWhiteSpace(entry.Raw))
            {
                error = "没有选择 hosts 记录。";
                return false;
            }
            try
            {
                var lines = File.ReadAllLines(HostsPath, Encoding.Default).ToList();
                var index = FindLine(lines, entry);
                if (index < 0)
                {
                    error = "这行内容已经变化，请刷新后重试。";
                    return false;
                }
                var line = lines[index];
                var trimmed = line.TrimStart();
                if (enabled)
                {
                    if (trimmed.StartsWith("#"))
                    {
                        var hash = line.IndexOf('#');
                        var prefix = line.Substring(0, hash).TrimEnd();
                        var rest = line.Substring(hash + 1).TrimStart();
                        lines[index] = string.IsNullOrEmpty(prefix) ? rest : prefix + " " + rest;
                    }
                }
                else if (!trimmed.StartsWith("#"))
                {
                    lines[index] = "# " + line;
                }
                return WriteHosts(lines, out error);
            }
            catch (UnauthorizedAccessException)
            {
                error = "写入 hosts 需要管理员权限。请以管理员身份运行 SmartSqlTools。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool AddHostsEntry(string address, string hostName, out string error)
        {
            error = string.Empty;
            IPAddress ip;
            if (!IPAddress.TryParse((address ?? string.Empty).Trim(), out ip))
            {
                error = "地址必须是合法的 IP，例如 127.0.0.1。";
                return false;
            }
            var name = (hostName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { ' ', '\t', '#', '\r', '\n' }) >= 0)
            {
                error = "主机名不能为空，也不能包含空格或 #。";
                return false;
            }
            try
            {
                var lines = File.Exists(HostsPath)
                    ? File.ReadAllLines(HostsPath, Encoding.Default).ToList()
                    : new List<string>();
                lines.Add(ip + "    " + name);
                return WriteHosts(lines, out error);
            }
            catch (UnauthorizedAccessException)
            {
                error = "写入 hosts 需要管理员权限。请以管理员身份运行 SmartSqlTools。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool RemoveHostsEntry(HostsEntry entry, out string error)
        {
            error = string.Empty;
            try
            {
                var lines = File.ReadAllLines(HostsPath, Encoding.Default).ToList();
                var index = FindLine(lines, entry);
                if (index < 0)
                {
                    error = "这行内容已经变化，请刷新后重试。";
                    return false;
                }
                lines.RemoveAt(index);
                return WriteHosts(lines, out error);
            }
            catch (UnauthorizedAccessException)
            {
                error = "写入 hosts 需要管理员权限。请以管理员身份运行 SmartSqlTools。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static int FindLine(List<string> lines, HostsEntry entry)
        {
            var index = entry.LineNumber - 1;
            if (index >= 0 && index < lines.Count && string.Equals(lines[index], entry.Raw,
                StringComparison.Ordinal))
            {
                return index;
            }
            return lines.FindIndex(l => string.Equals(l, entry.Raw, StringComparison.Ordinal));
        }

        private static bool WriteHosts(List<string> lines, out string error)
        {
            error = string.Empty;
            try
            {
                var backup = HostsPath + ".bak-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                if (File.Exists(HostsPath)) File.Copy(HostsPath, backup, true);
                var tmp = HostsPath + ".smartSqlTools.tmp";
                File.WriteAllLines(tmp, lines, Encoding.Default);
                if (File.Exists(HostsPath)) File.Delete(HostsPath);
                File.Move(tmp, HostsPath);
                FlushDnsQuiet();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                error = "写入 hosts 需要管理员权限。请以管理员身份运行 SmartSqlTools。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void FlushDnsQuiet()
        {
            try
            {
                ShellRunner.Run(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns", 8000);
            }
            catch
            {
            }
        }

        public static Task<SpeedTestResult> TestSpeedAsync(CancellationToken token, Action<string> progress)
        {
            return Task.Run(async () =>
            {
                var result = new SpeedTestResult { TestedAt = DateTime.Now, Server = "Cloudflare" };
                try
                {
                    if (progress != null) progress("正在测试延迟...");
                    using (var ping = new Ping())
                    {
                        var replies = new List<long>();
                        for (var i = 0; i < 3; i++)
                        {
                            var reply = await ping.SendPingAsync("1.1.1.1", 3000).ConfigureAwait(false);
                            if (reply.Status == IPStatus.Success) replies.Add(reply.RoundtripTime);
                        }
                        if (replies.Count > 0) result.LatencyMs = (long)replies.Average();
                    }

                    if (progress != null) progress("正在测试下载（约 10 MB）...");
                    var downloadUrl = "https://speed.cloudflare.com/__down?bytes=10000000&r="
                        + Guid.NewGuid().ToString("N");
                    var watch = Stopwatch.StartNew();
                    using (var response = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead,
                        token).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        long read = 0;
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            var buffer = new byte[81920];
                            int count;
                            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, token)
                                .ConfigureAwait(false)) > 0)
                            {
                                read += count;
                                token.ThrowIfCancellationRequested();
                            }
                        }
                        watch.Stop();
                        result.DownloadBytes = read;
                        if (watch.Elapsed.TotalSeconds > 0.2)
                        {
                            result.DownloadMbps = read * 8.0 / watch.Elapsed.TotalSeconds / 1000000.0;
                        }
                    }

                    if (progress != null) progress("正在测试上传（约 3 MB）...");
                    var payload = new byte[3 * 1024 * 1024];
                    using (var random = RandomNumberGenerator.Create())
                    {
                        random.GetBytes(payload);
                    }
                    using (var content = new ByteArrayContent(payload))
                    {
                        content.Headers.ContentType =
                            new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                        var upWatch = Stopwatch.StartNew();
                        using (var response = await Http.PostAsync("https://speed.cloudflare.com/__up", content,
                            token).ConfigureAwait(false))
                        {
                            response.EnsureSuccessStatusCode();
                        }
                        upWatch.Stop();
                        result.UploadBytes = payload.Length;
                        if (upWatch.Elapsed.TotalSeconds > 0.2)
                        {
                            result.UploadMbps = payload.Length * 8.0 / upWatch.Elapsed.TotalSeconds / 1000000.0;
                        }
                    }
                    if (progress != null) progress("测速完成。");
                }
                catch (OperationCanceledException)
                {
                    result.Error = "测速已取消或超时。";
                }
                catch (Exception ex)
                {
                    result.Error = ex.Message;
                }
                return result;
            }, token);
        }

        public static NetworkRepairResult FlushDns(CancellationToken token)
        {
            return RunRepair("刷新 DNS 缓存", Path.Combine(Environment.SystemDirectory, "ipconfig.exe"),
                "/flushdns", false, token);
        }

        public static NetworkRepairResult ResetWinsock(CancellationToken token)
        {
            if (!IntegrityService.IsAdministrator())
            {
                return new NetworkRepairResult
                {
                    Action = "重置 Winsock",
                    Success = false,
                    Output = "需要管理员权限。请以管理员身份重新启动 SmartSqlTools。",
                    NeedsReboot = false
                };
            }
            return RunRepair("重置 Winsock", Path.Combine(Environment.SystemDirectory, "netsh.exe"),
                "winsock reset", true, token);
        }

        public static NetworkRepairResult ResetTcpIp(CancellationToken token)
        {
            if (!IntegrityService.IsAdministrator())
            {
                return new NetworkRepairResult
                {
                    Action = "重置 TCP/IP",
                    Success = false,
                    Output = "需要管理员权限。请以管理员身份重新启动 SmartSqlTools。",
                    NeedsReboot = false
                };
            }
            return RunRepair("重置 TCP/IP", Path.Combine(Environment.SystemDirectory, "netsh.exe"),
                "int ip reset", true, token);
        }

        private static NetworkRepairResult RunRepair(string action, string exe, string arguments,
            bool needsReboot, CancellationToken token)
        {
            var result = ShellRunner.Run(exe, arguments, 60000, null, token);
            return new NetworkRepairResult
            {
                Action = action,
                Success = result.Success,
                Output = string.IsNullOrWhiteSpace(result.Text) ? "命令已执行。" : result.Text,
                NeedsReboot = needsReboot && result.Success
            };
        }
    }
}
