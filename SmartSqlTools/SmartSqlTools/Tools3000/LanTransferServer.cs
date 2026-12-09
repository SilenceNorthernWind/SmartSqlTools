using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 局域网文件互传：TcpListener 上的极简 HTTP 服务。
    /// 手机/电脑浏览器打开二维码地址即可上传下载；令牌写在 URL 中，避免同网段随意访问。
    /// AWDL / MTA 属于私有或未公开协议，应用层无法可靠实现，这里提供可用的局域网替代方案。
    /// </summary>
    public sealed class LanTransferServer : IDisposable
    {
        private readonly int _port;
        private readonly string _folder;
        private readonly string _token;
        private TcpListener _listener;
        private CancellationTokenSource _cts;

        public event EventHandler<string> FileReceived;

        public LanTransferServer(int port, string folder)
        {
            _port = Math.Max(1024, port);
            _folder = Tools3000ConfigService.ExpandPath(folder);
            _token = Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        public bool IsRunning => _listener != null;
        public string Folder => _folder;
        public string Token => _token;
        public string Url { get; private set; }
        public List<string> Addresses { get; private set; } = new List<string>();

        public bool Start(out string error)
        {
            error = null;
            if (_listener != null)
            {
                return true;
            }
            try
            {
                var dir = string.IsNullOrWhiteSpace(_folder)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SmartSQL传送")
                    : _folder;
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                Addresses = GetLocalIPv4();
                if (Addresses.Count == 0)
                {
                    error = "未找到可用的局域网 IPv4 地址，请先连接 Wi-Fi 或有线网络";
                    return false;
                }

                _listener = new TcpListener(IPAddress.Any, _port);
                _listener.Start();
                _cts = new CancellationTokenSource();
                Url = $"http://{Addresses[0]}:{_port}/t/{_token}/";
                var token = _cts.Token;
                Task.Run(() => AcceptLoop(token));
                return true;
            }
            catch (Exception ex)
            {
                error = "启动失败：" + ex.Message;
                Stop();
                return false;
            }
        }

        public void Stop()
        {
            try
            {
                _cts?.Cancel();
            }
            catch
            {
            }
            try
            {
                _listener?.Stop();
            }
            catch
            {
            }
            _listener = null;
            _cts?.Dispose();
            _cts = null;
        }

        private async Task AcceptLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                }
                catch
                {
                    break;
                }
                var ignored = Task.Run(() => HandleClient(client, token));
            }
        }

        private void HandleClient(TcpClient client, CancellationToken token)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 30000;
                    client.SendTimeout = 30000;
                    using (var stream = client.GetStream())
                    {
                        var header = ReadHeader(stream, out var leftover);
                        if (header == null)
                        {
                            return;
                        }
                        var requestLine = header[0];
                        var parts = requestLine.Split(' ');
                        if (parts.Length < 2)
                        {
                            WriteText(stream, 400, "Bad Request", "text/plain", "bad request");
                            return;
                        }
                        var method = parts[0].ToUpperInvariant();
                        var rawPath = parts[1];

                        var queryIndex = rawPath.IndexOf('?');
                        var query = string.Empty;
                        if (queryIndex >= 0)
                        {
                            query = rawPath.Substring(queryIndex + 1);
                            rawPath = rawPath.Substring(0, queryIndex);
                        }

                        var tokenPrefix = "/t/" + _token;
                        if (!rawPath.StartsWith(tokenPrefix, StringComparison.Ordinal))
                        {
                            WriteText(stream, 403, "Forbidden", "text/plain; charset=utf-8", "令牌无效或已过期");
                            return;
                        }
                        var action = rawPath.Substring(tokenPrefix.Length).Trim('/');
                        var queryMap = ParseQuery(query);

                        if (method == "GET" && action.Length == 0)
                        {
                            WriteText(stream, 200, "OK", "text/html; charset=utf-8", BuildPage());
                        }
                        else if (method == "GET" && action == "list")
                        {
                            WriteText(stream, 200, "OK", "application/json; charset=utf-8", BuildFileList());
                        }
                        else if (method == "GET" && action == "download")
                        {
                            Download(stream, GetValue(queryMap, "name"));
                        }
                        else if (method == "POST" && action == "upload")
                        {
                            Upload(stream, header, leftover, GetValue(queryMap, "name"), token);
                        }
                        else
                        {
                            WriteText(stream, 404, "Not Found", "text/plain; charset=utf-8", "not found");
                        }
                    }
                }
                catch
                {
                    // 单个连接异常不影响服务
                }
            }
        }

        private static List<string> ReadHeader(NetworkStream stream, out byte[] leftover)
        {
            leftover = Array.Empty<byte>();
            var buffer = new List<byte>(8192);
            var chunk = new byte[4096];
            var marker = new byte[] { 13, 10, 13, 10 };
            while (buffer.Count < 64 * 1024)
            {
                var read = stream.Read(chunk, 0, chunk.Length);
                if (read <= 0)
                {
                    return null;
                }
                buffer.AddRange(chunk.Take(read));
                var index = IndexOf(buffer, marker);
                if (index < 0)
                {
                    continue;
                }
                var headerLength = index + marker.Length;
                var headerText = Encoding.ASCII.GetString(buffer.ToArray(), 0, index);
                var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None).ToList();
                if (lines.Count == 0)
                {
                    return null;
                }
                leftover = buffer.Skip(headerLength).ToArray();
                return lines;
            }
            return null;
        }

        private static int IndexOf(List<byte> data, byte[] pattern)
        {
            for (var i = 0; i <= data.Count - pattern.Length; i++)
            {
                var match = true;
                for (var j = 0; j < pattern.Length; j++)
                {
                    if (data[i + j] != pattern[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    return i;
                }
            }
            return -1;
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in (query ?? string.Empty).Split('&'))
            {
                if (string.IsNullOrWhiteSpace(pair))
                {
                    continue;
                }
                var index = pair.IndexOf('=');
                var key = index < 0 ? pair : pair.Substring(0, index);
                var value = index < 0 ? string.Empty : pair.Substring(index + 1);
                try
                {
                    map[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
                }
                catch
                {
                    map[key] = value;
                }
            }
            return map;
        }

        private static string GetValue(Dictionary<string, string> map, string key)
        {
            return map.TryGetValue(key, out var value) ? value : string.Empty;
        }

        private void Download(NetworkStream stream, string name)
        {
            var safe = SanitizeName(name);
            var path = Path.Combine(_folder, safe);
            if (!File.Exists(path))
            {
                WriteText(stream, 404, "Not Found", "text/plain; charset=utf-8", "文件不存在");
                return;
            }
            var info = new FileInfo(path);
            var header = "HTTP/1.1 200 OK\r\n" +
                         "Content-Type: application/octet-stream\r\n" +
                         $"Content-Length: {info.Length}\r\n" +
                         $"Content-Disposition: attachment; filename=\"{Uri.EscapeDataString(safe)}\"\r\n" +
                         "Connection: close\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(header);
            stream.Write(bytes, 0, bytes.Length);
            using (var file = File.OpenRead(path))
            {
                file.CopyTo(stream, 64 * 1024);
            }
            stream.Flush();
        }

        private void Upload(NetworkStream stream, List<string> header, byte[] leftover, string name, CancellationToken token)
        {
            long contentLength = 0;
            foreach (var line in header.Skip(1))
            {
                var index = line.IndexOf(':');
                if (index <= 0)
                {
                    continue;
                }
                if (string.Equals(line.Substring(0, index).Trim(), "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    long.TryParse(line.Substring(index + 1).Trim(), out contentLength);
                }
            }
            if (contentLength <= 0 || contentLength > 4L * 1024 * 1024 * 1024)
            {
                WriteText(stream, 411, "Length Required", "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid length\"}");
                return;
            }

            var safe = SanitizeName(name);
            var target = UniquePath(safe);
            using (var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var remaining = contentLength;
                if (leftover != null && leftover.Length > 0)
                {
                    var take = (int)Math.Min(leftover.Length, remaining);
                    file.Write(leftover, 0, take);
                    remaining -= take;
                }
                var buffer = new byte[64 * 1024];
                while (remaining > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (read <= 0)
                    {
                        break;
                    }
                    file.Write(buffer, 0, read);
                    remaining -= read;
                }
            }

            FileReceived?.Invoke(this, target);
            var json = "{\"ok\":true,\"name\":\"" + JsonEscape(Path.GetFileName(target)) + "\"}";
            WriteText(stream, 200, "OK", "application/json; charset=utf-8", json);
        }

        private string UniquePath(string name)
        {
            var path = Path.Combine(_folder, name);
            if (!File.Exists(path))
            {
                return path;
            }
            var baseName = Path.GetFileNameWithoutExtension(name);
            var ext = Path.GetExtension(name);
            for (var i = 1; i < 1000; i++)
            {
                path = Path.Combine(_folder, $"{baseName}_{i}{ext}");
                if (!File.Exists(path))
                {
                    return path;
                }
            }
            return Path.Combine(_folder, $"{baseName}_{DateTime.Now:HHmmssfff}{ext}");
        }

        private static string SanitizeName(string name)
        {
            var value = Path.GetFileName((name ?? string.Empty).Trim());
            if (string.IsNullOrWhiteSpace(value))
            {
                return "file_" + DateTime.Now.ToString("HHmmssfff");
            }
            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                value = value.Replace(invalid, '_');
            }
            return value;
        }

        private string BuildFileList()
        {
            try
            {
                var files = Directory.EnumerateFiles(_folder)
                    .Select(Path.GetFileName)
                    .Where(x => x != null)
                    .Select(x => new FileInfo(Path.Combine(_folder, x)))
                    .Where(x => x.Exists)
                    .OrderByDescending(x => x.LastWriteTime)
                    .Take(200)
                    .Select(x => "{\"name\":\"" + JsonEscape(x.Name) + "\",\"size\":" + x.Length +
                                 ",\"sizeText\":\"" + FormatSize(x.Length) + "\",\"time\":\"" +
                                 x.LastWriteTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "\"}")
                    .ToList();
                return "[" + string.Join(",", files) + "]";
            }
            catch
            {
                return "[]";
            }
        }

        private string BuildPage()
        {
            var html = PageTemplate
                .Replace("__TOKEN__", _token)
                .Replace("__FOLDER__", JsonEscape(Path.GetFileName(_folder)));
            return html;
        }

        private static string FormatSize(long size)
        {
            if (size < 1024) return size + " B";
            if (size < 1024 * 1024) return (size / 1024.0).ToString("0.0") + " KB";
            if (size < 1024L * 1024 * 1024) return (size / 1024.0 / 1024).ToString("0.0") + " MB";
            return (size / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
        }

        private static string JsonEscape(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            var builder = new StringBuilder(text.Length + 8);
            foreach (var c in text)
            {
                switch (c)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (c < 32)
                        {
                            builder.Append("\\u").Append(((int)c).ToString("x4"));
                        }
                        else
                        {
                            builder.Append(c);
                        }
                        break;
                }
            }
            return builder.ToString();
        }

        private static void WriteText(NetworkStream stream, int code, string reason, string contentType, string body)
        {
            var bytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
            var header = $"HTTP/1.1 {code} {reason}\r\n" +
                         $"Content-Type: {contentType}\r\n" +
                         $"Content-Length: {bytes.Length}\r\n" +
                         "Cache-Control: no-store\r\n" +
                         "Connection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        private sealed class IpCandidate
        {
            public string Ip;
            public int Score;
            public int Index;
        }

        /// <summary>
        /// 按“真实局域网优先”排序本机 IPv4：优先有网关的 Wi-Fi / 以太网，
        /// 把 VMware / Hyper-V / WSL / VPN 等虚拟网卡排到后面。
        /// </summary>
        public static List<string> GetLocalIPv4()
        {
            var candidates = new List<IpCandidate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var index = 0;
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    {
                        continue;
                    }

                    var name = ((nic.Name ?? string.Empty) + " " + (nic.Description ?? string.Empty))
                        .ToLowerInvariant();
                    var isVirtual = IsVirtualAdapter(name);

                    var score = 0;
                    switch (nic.NetworkInterfaceType)
                    {
                        case NetworkInterfaceType.Wireless80211:
                            score = 100;
                            break;
                        case NetworkInterfaceType.Ethernet:
                        case NetworkInterfaceType.GigabitEthernet:
                        case NetworkInterfaceType.FastEthernetT:
                        case NetworkInterfaceType.FastEthernetFx:
                            score = 90;
                            break;
                        default:
                            score = 20;
                            break;
                    }
                    if (isVirtual)
                    {
                        score -= 500;
                    }
                    if (nic.GetIPProperties().GatewayAddresses.Any(g =>
                        g.Address != null &&
                        g.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !g.Address.Equals(IPAddress.Any)))
                    {
                        score += 120;
                    }

                    foreach (var address in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (address.Address.AddressFamily != AddressFamily.InterNetwork)
                        {
                            continue;
                        }
                        var ip = address.Address.ToString();
                        if (IPAddress.IsLoopback(address.Address) || ip.StartsWith("169.254."))
                        {
                            continue;
                        }
                        if (!seen.Add(ip))
                        {
                            continue;
                        }
                        var addressScore = score;
                        if (ip.StartsWith("192.168."))
                        {
                            addressScore += 20;
                        }
                        else if (ip.StartsWith("10."))
                        {
                            addressScore += 15;
                        }
                        candidates.Add(new IpCandidate { Ip = ip, Score = addressScore, Index = index++ });
                    }
                }
            }
            catch
            {
            }

            return candidates
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Index)
                .Select(x => x.Ip)
                .ToList();
        }

        private static bool IsVirtualAdapter(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            var keywords = new[]
            {
                "vmware", "virtualbox", "hyper-v", "vethernet", "wsl", "docker",
                "tap-", "tap adapter", "openvpn", "wireguard", "vpn", "zerotier",
                "tailscale", "bluetooth", "pseudo", "teredo", "isatap", "npcap",
                "virtual", "loopback"
            };
            return keywords.Any(name.Contains);
        }

        public void Dispose()
        {
            Stop();
        }

        private const string PageTemplate = @"<!DOCTYPE html>
<html lang=""zh-CN""><head><meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<title>SmartSQL 局域网互传</title>
<style>
*{box-sizing:border-box}body{margin:0;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI','Microsoft YaHei',sans-serif;background:#f4f6f8;color:#2f3b45}
.wrap{max-width:760px;margin:0 auto;padding:20px}
h1{font-size:20px;margin:8px 0}h2{font-size:15px;margin:22px 0 8px}
.hint{color:#7b8794;font-size:12px;line-height:1.6}
.drop{margin-top:16px;padding:38px 16px;text-align:center;border:2px dashed #b8c4cf;border-radius:10px;background:#fff;color:#5c6b77;cursor:pointer}
.drop.over{border-color:#2f9cf4;background:#f0f8ff}
.status{min-height:20px;margin-top:10px;font-size:12px;color:#2f9cf4}
ul{list-style:none;padding:0;margin:0;background:#fff;border-radius:10px;overflow:hidden}
li{display:flex;justify-content:space-between;gap:10px;padding:10px 12px;border-bottom:1px solid #eef2f5;font-size:13px}
li:last-child{border-bottom:none}li span{color:#8a97a3;white-space:nowrap}a{color:#1a73c7;text-decoration:none;word-break:break-all}
</style></head>
<body><div class=""wrap"">
<h1>SmartSQL 局域网互传</h1>
<p class=""hint"">同一 Wi-Fi 下直接上传/下载。传输走明文 HTTP，仅限可信网络；接收目录：__FOLDER__。</p>
<div id=""drop"" class=""drop"">点击选择文件，或把文件拖到这里上传<input id=""picker"" type=""file"" multiple hidden></div>
<div id=""status"" class=""status""></div>
<h2>已接收文件</h2><ul id=""files""></ul>
</div>
<script>
var picker=document.getElementById('picker');
var drop=document.getElementById('drop');
var statusEl=document.getElementById('status');
var filesEl=document.getElementById('files');
drop.onclick=function(){picker.click();};
drop.ondragover=function(e){e.preventDefault();drop.classList.add('over');};
drop.ondragleave=function(){drop.classList.remove('over');};
drop.ondrop=function(e){e.preventDefault();drop.classList.remove('over');upload(e.dataTransfer.files);};
picker.onchange=function(){upload(picker.files);};
async function upload(list){
  if(!list||!list.length){return;}
  for(var i=0;i<list.length;i++){
    var f=list[i];
    statusEl.textContent='上传中：'+f.name;
    try{
      var r=await fetch('./upload?name='+encodeURIComponent(f.name),{method:'POST',body:f});
      if(!r.ok){statusEl.textContent='上传失败：'+f.name;continue;}
    }catch(err){statusEl.textContent='上传失败：'+f.name+' '+err;continue;}
  }
  statusEl.textContent='上传完成';
  refresh();
}
async function refresh(){
  try{
    var r=await fetch('./list');var arr=await r.json();filesEl.innerHTML='';
    arr.forEach(function(x){
      var li=document.createElement('li');
      var a=document.createElement('a');
      a.href='./download?name='+encodeURIComponent(x.name);a.textContent=x.name;
      var s=document.createElement('span');s.textContent=x.sizeText+' · '+x.time;
      li.appendChild(a);li.appendChild(s);filesEl.appendChild(li);
    });
  }catch(err){statusEl.textContent='读取文件列表失败';}
}
refresh();
</script></body></html>";
    }
}
