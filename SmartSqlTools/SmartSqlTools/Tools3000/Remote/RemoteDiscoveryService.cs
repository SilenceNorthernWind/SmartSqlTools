using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace SmartSqlTools.Tools3000.Remote
{
    public sealed class RemoteDiscoveryInfo
    {
        public string Name { get; set; }
        public string Address { get; set; }
        public int Port { get; set; }
        public string Fingerprint { get; set; }

        public string Display
        {
            get
            {
                var fingerprint = string.IsNullOrEmpty(Fingerprint)
                    ? "--------"
                    : Fingerprint.Substring(0, Math.Min(8, Fingerprint.Length));
                return (string.IsNullOrWhiteSpace(Name) ? Address : Name) +
                       " · " + Address + ":" + Port + " · " + fingerprint;
            }
        }
    }

    /// <summary>
    /// 局域网发现（参考 Oink 的“同一网段自动找到设备”）：控制端 UDP 广播探测，
    /// 被控端只回应固定探测串，不泄露密钥；回应包含设备名、监听端口与设备指纹。
    /// </summary>
    public static class RemoteDiscoveryService
    {
        internal const string RequestText = "SMARTSQLTOOLS-DISCOVER/1";

        public static List<RemoteDiscoveryInfo> Discover(int discoveryPort, TimeSpan timeout)
        {
            var results = new Dictionary<string, RemoteDiscoveryInfo>(StringComparer.OrdinalIgnoreCase);
            if (discoveryPort < 1024 || discoveryPort > 65535)
            {
                return new List<RemoteDiscoveryInfo>();
            }
            using (var udp = new UdpClient())
            {
                try
                {
                    udp.EnableBroadcast = true;
                    udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
                    udp.Client.ReceiveTimeout = 250;
                }
                catch
                {
                    return new List<RemoteDiscoveryInfo>();
                }

                var request = Encoding.UTF8.GetBytes(RequestText);
                foreach (var address in GetBroadcastAddresses())
                {
                    try
                    {
                        udp.Send(request, request.Length, new IPEndPoint(address, discoveryPort));
                    }
                    catch
                    {
                    }
                }

                var deadline = DateTime.UtcNow + timeout;
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        var remote = new IPEndPoint(IPAddress.Any, 0);
                        var data = udp.Receive(ref remote);
                        var info = Parse(data, remote.Address);
                        if (info != null)
                        {
                            results[info.Fingerprint ?? (info.Address + ":" + info.Port)] = info;
                        }
                    }
                    catch (SocketException)
                    {
                    }
                    catch
                    {
                    }
                }
            }
            return results.Values
                .OrderBy(i => i.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static RemoteDiscoveryInfo Parse(byte[] data, IPAddress source)
        {
            try
            {
                var text = Encoding.UTF8.GetString(data ?? Array.Empty<byte>());
                if (text.IndexOf("SmartSqlTools", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return null;
                }
                var root = JObject.Parse(text);
                var port = (int?)root["Port"] ?? 0;
                if (port < 1024 || port > 65535)
                {
                    return null;
                }
                return new RemoteDiscoveryInfo
                {
                    Name = (string)root["Name"],
                    Address = source.ToString(),
                    Port = port,
                    Fingerprint = (string)root["Fingerprint"]
                };
            }
            catch
            {
                return null;
            }
        }

        private static IEnumerable<IPAddress> GetBroadcastAddresses()
        {
            var result = new List<IPAddress>();
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }
                    IPInterfaceProperties properties;
                    try
                    {
                        properties = nic.GetIPProperties();
                    }
                    catch
                    {
                        continue;
                    }
                    foreach (var unicast in properties.UnicastAddresses)
                    {
                        if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                            unicast.IPv4Mask == null)
                        {
                            continue;
                        }
                        var address = unicast.Address.GetAddressBytes();
                        var mask = unicast.IPv4Mask.GetAddressBytes();
                        if (address.Length != 4 || mask.Length != 4)
                        {
                            continue;
                        }
                        var broadcast = new byte[4];
                        for (var i = 0; i < 4; i++)
                        {
                            broadcast[i] = (byte)(address[i] | (mask[i] ^ 0xFF));
                        }
                        var ip = new IPAddress(broadcast);
                        if (!result.Contains(ip))
                        {
                            result.Add(ip);
                        }
                    }
                }
            }
            catch
            {
            }
            if (!result.Contains(IPAddress.Broadcast))
            {
                result.Add(IPAddress.Broadcast);
            }
            return result;
        }
    }

    /// <summary>
    /// 被控端探测器：监听 UDP 发现端口，收到固定探测串后回复本机名称、监听端口与设备指纹。
    /// </summary>
    public sealed class RemoteDiscoveryResponder : IDisposable
    {
        private readonly int _discoveryPort;
        private readonly int _servicePort;
        private readonly string _fingerprint;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private UdpClient _udp;
        private Thread _thread;

        public RemoteDiscoveryResponder(int discoveryPort, int servicePort, string fingerprint)
        {
            _discoveryPort = discoveryPort;
            _servicePort = servicePort;
            _fingerprint = fingerprint;
        }

        public bool Start(out string error)
        {
            error = null;
            if (_discoveryPort < 1024 || _discoveryPort > 65535)
            {
                error = "局域网发现端口需在 1024-65535 之间";
                return false;
            }
            try
            {
                _udp = new UdpClient();
                _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udp.Client.Bind(new IPEndPoint(IPAddress.Any, _discoveryPort));
            }
            catch (Exception ex)
            {
                error = "UDP " + _discoveryPort + " 监听失败：" + ex.Message;
                try
                {
                    _udp?.Close();
                }
                catch
                {
                }
                _udp = null;
                return false;
            }
            _thread = new Thread(Loop) { IsBackground = true, Name = "SmartSqlToolsRemoteDiscovery" };
            _thread.Start();
            return true;
        }

        private void Loop()
        {
            var remote = new IPEndPoint(IPAddress.Any, 0);
            while (!_cts.IsCancellationRequested)
            {
                byte[] data;
                try
                {
                    data = _udp.Receive(ref remote);
                }
                catch
                {
                    if (_cts.IsCancellationRequested)
                    {
                        return;
                    }
                    Thread.Sleep(80);
                    continue;
                }
                try
                {
                    var text = Encoding.UTF8.GetString(data ?? Array.Empty<byte>());
                    if (!string.Equals(text, RemoteDiscoveryService.RequestText, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    var response = new JObject
                    {
                        ["App"] = "SmartSqlTools",
                        ["Version"] = 1,
                        ["Name"] = Environment.MachineName,
                        ["Port"] = _servicePort,
                        ["Fingerprint"] = _fingerprint ?? string.Empty
                    }.ToString();
                    var payload = Encoding.UTF8.GetBytes(response);
                    _udp.Send(payload, payload.Length, remote);
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            try
            {
                _cts.Cancel();
            }
            catch
            {
            }
            try
            {
                _udp?.Close();
            }
            catch
            {
            }
            _udp = null;
        }
    }
}
