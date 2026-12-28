using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 被控端：监听、SecureP2PTransport（PSK + TLS，必要时 PSK-AES 降级）、
    /// 加密通道内双向审批、屏幕推流与输入注入。
    /// 安全桌面（UAC / 锁屏）下输入注入会被系统隔离，连接保持但无法操作。
    /// </summary>
    public sealed class RemoteHostServer : IDisposable
    {
        private readonly object _sync = new object();
        private readonly int _port;
        private readonly string _psk;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private TcpListener _listener;
        private TcpClient _client;
        private RemoteChannel _channel;
        private SecureP2PTransport _transport;
        private RemoteDiscoveryResponder _discovery;
        private Thread _acceptThread;
        private IntPtr _hook;
        private NativeMethods.LowLevelKeyboardProc _hookProc;
        private int _escapeCount;
        private long _escapeWindowStart;
        private volatile bool _running;
        private volatile bool _clipboardSync = true;
        private volatile bool _audioEnabled;
        private readonly RemoteTransfer.FileReceiver _fileReceiver;
        private string _receivedFile;

        public event EventHandler<string> StatusChanged;

        /// <summary>
        /// 加密通道建立后的本机审批回调；返回 false 表示拒绝本次会话。
        /// UI 层需要把回调切回 Dispatcher 线程再弹窗。
        /// </summary>
        public Func<RemoteApprovalInfo, bool> ApprovalHandler { get; set; }

        /// <summary>
        /// 可信设备库里的对端可以直接建立会话，不再弹审批框（参考 Oink 的配对后直控）。
        /// </summary>
        public bool AutoApproveTrusted { get; set; } = true;

        /// <summary>局域网发现 UDP 端口，0 或非法值表示不广播。</summary>
        public int DiscoveryPort { get; set; } = 18767;

        public RemoteHostServer(int port, string psk)
        {
            _port = port;
            _psk = string.IsNullOrEmpty(psk) ? "SmartSqlTools" : psk;
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads", "SmartSqlTools接收");
            _fileReceiver = new RemoteTransfer.FileReceiver(folder);
            _fileReceiver.FileReceived += (s, path) =>
            {
                _receivedFile = path;
                SetClipboardFiles(new[] { path });
            };
        }

        public bool IsRunning => _running;

        public string Endpoint => $"0.0.0.0:{_port}";

        public bool ClipboardSyncEnabled
        {
            get => _clipboardSync;
            set => _clipboardSync = value;
        }

        public void Start()
        {
            if (_running)
            {
                return;
            }
            try
            {
                _listener = new TcpListener(IPAddress.Any, _port);
                _listener.Start();
                _running = true;
                InstallEscapeHook();
                StartDiscovery();
                _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "SmartSqlToolsRemoteAccept" };
                _acceptThread.Start();
                Raise($"已监听 {Endpoint}");
            }
            catch (Exception ex)
            {
                _running = false;
                try
                {
                    _listener?.Stop();
                }
                catch
                {
                }
                _listener = null;
                Raise("启动失败：" + ex.Message);
                throw;
            }
        }

        public void Stop()
        {
            if (!_running && _listener == null)
            {
                return;
            }
            _running = false;
            try
            {
                _cts.Cancel();
            }
            catch
            {
            }
            UninstallEscapeHook();
            StopDiscovery();
            CloseClient();
            try
            {
                _listener?.Stop();
            }
            catch
            {
            }
            _listener = null;
            _audioEnabled = false;
            try
            {
                _fileReceiver.Dispose();
            }
            catch
            {
            }
            Raise("已停止监听");
        }

        public void Dispose()
        {
            Stop();
        }

        private void StartDiscovery()
        {
            StopDiscovery();
            var responder = new RemoteDiscoveryResponder(
                DiscoveryPort, _port, SecureP2PTransport.LocalDeviceFingerprint);
            string error;
            if (responder.Start(out error))
            {
                _discovery = responder;
            }
            else
            {
                Raise("局域网发现未启用：" + error);
            }
        }

        private void StopDiscovery()
        {
            var discovery = _discovery;
            _discovery = null;
            if (discovery != null)
            {
                try
                {
                    discovery.Dispose();
                }
                catch
                {
                }
            }
        }

        private void AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client = null;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch
                {
                    break;
                }
                if (client == null)
                {
                    continue;
                }
                lock (_sync)
                {
                    // 只有已经完成握手/审批的会话才占位；握手失败的连接不能阻塞
                    // 客户端从 TLS 降级到 PSK-AES 的第二次连接。
                    if (_channel != null || _client != null)
                    {
                        try
                        {
                            client.Close();
                        }
                        catch
                        {
                        }
                        continue;
                    }
                }
                var thread = new Thread(() => HandleClient(client)) { IsBackground = true, Name = "SmartSqlToolsRemoteSession" };
                thread.Start();
            }
        }

        private void HandleClient(TcpClient client)
        {
            SecureP2PTransport transport = null;
            RemoteChannel channel = null;
            try
            {
                transport = SecureP2PTransport.Accept(client, _psk, TimeSpan.FromSeconds(20));
                channel = transport.CreateChannel();

                var endpoint = (IPEndPoint)client.Client.RemoteEndPoint;
                var approval = BuildApprovalInfo("host", endpoint.Address + ":" + endpoint.Port, transport);
                var trusted = RemoteTrustStore.IsTrusted(transport.RemoteFingerprint);
                var handler = ApprovalHandler;
                bool allow;
                if (trusted && AutoApproveTrusted)
                {
                    allow = true;
                }
                else
                {
                    allow = handler == null || SafeApprove(handler, approval);
                }

                // 双向审批在加密通道内交换：双方都发送自己的决定，再读取对方决定。
                channel.Write(RemoteProtocol.TypeApprovalResult, new[] { (byte)(allow ? 1 : 0) });
                var peer = channel.Read();
                var peerAllowed = peer != null &&
                                  peer.Type == RemoteProtocol.TypeApprovalResult &&
                                  peer.Payload.Length > 0 &&
                                  peer.Payload[0] != 0;
                if (!allow || !peerAllowed)
                {
                    Raise(!allow ? "本机拒绝远程连接" : "对方拒绝了连接请求");
                    return;
                }

                // 首次人工核对验证码并勾选“记住此设备”后，写入可信设备库。
                if (!trusted && handler != null && approval.Remember)
                {
                    RemoteTrustStore.Remember(
                        transport.RemoteFingerprint,
                        "远程设备 " + endpoint.Address,
                        endpoint.Address.ToString(),
                        0,
                        _psk,
                        "host");
                }
                else if (trusted)
                {
                    RemoteTrustStore.Touch(transport.RemoteFingerprint, "host");
                }

                lock (_sync)
                {
                    _client = client;
                    _transport = transport;
                    _channel = channel;
                }
                Raise((trusted && AutoApproveTrusted ? "可信设备直连：" : "已连接：") +
                      $"{endpoint.Address} · {transport.Cipher} · 验证码 {transport.VerificationCode}");

                var bounds = Capture.ScreenCaptureService.GetVirtualScreenBounds();
                var info = new byte[16];
                RemoteProtocol.WriteInt(info, 0, bounds.Left);
                RemoteProtocol.WriteInt(info, 4, bounds.Top);
                RemoteProtocol.WriteInt(info, 8, bounds.Width);
                RemoteProtocol.WriteInt(info, 12, bounds.Height);
                channel.Write(RemoteProtocol.TypeHostInfo, info);
                channel.Write(RemoteProtocol.TypeMonitorLayout,
                    RemoteTransfer.BuildMonitorLayout(Capture.ScreenCaptureService.GetMonitorBounds()));

                var captureThread = new Thread(() => CaptureLoop(channel)) { IsBackground = true, Name = "SmartSqlToolsRemoteCapture" };
                var clipboardThread = new Thread(() => ClipboardLoop(channel)) { IsBackground = true, Name = "SmartSqlToolsRemoteClipboard" };
                var stateThread = new Thread(() => StateLoop(channel)) { IsBackground = true, Name = "SmartSqlToolsRemoteState" };
                clipboardThread.SetApartmentState(ApartmentState.STA);
                captureThread.Start();
                clipboardThread.Start();
                stateThread.Start();

                InputLoop(channel);
            }
            catch (Exception ex)
            {
                // TLS 服务端握手失败时客户端会自动降级重连，这不是会话错误，不打扰用户。
                if (ex.Message.IndexOf("TLS 服务端握手失败", StringComparison.Ordinal) < 0)
                {
                    Raise("会话结束：" + ex.Message);
                }
            }
            finally
            {
                CloseClient();
            }
        }

        private static RemoteApprovalInfo BuildApprovalInfo(string role, string peer, SecureP2PTransport transport)
        {
            return new RemoteApprovalInfo
            {
                Role = role,
                Peer = peer,
                VerificationCode = transport.VerificationCode,
                RemoteFingerprint = transport.RemoteFingerprint,
                Cipher = transport.Cipher
            };
        }

        private static bool SafeApprove(Func<RemoteApprovalInfo, bool> handler, RemoteApprovalInfo info)
        {
            try
            {
                return handler(info);
            }
            catch
            {
                return false;
            }
        }

        private void InputLoop(RemoteChannel channel)
        {
            while (!_cts.IsCancellationRequested)
            {
                var message = channel.Read();
                if (message == null)
                {
                    return;
                }
                switch (message.Type)
                {
                    case RemoteProtocol.TypeMouseMove:
                        if (message.Payload.Length >= 8)
                        {
                            RemoteInputInjector.MoveTo(
                                RemoteProtocol.ReadInt(message.Payload, 0),
                                RemoteProtocol.ReadInt(message.Payload, 4));
                        }
                        break;
                    case RemoteProtocol.TypeMouseButton:
                        if (message.Payload.Length >= 10)
                        {
                            var button = message.Payload[0];
                            var down = message.Payload[1] != 0;
                            RemoteInputInjector.MoveTo(
                                RemoteProtocol.ReadInt(message.Payload, 2),
                                RemoteProtocol.ReadInt(message.Payload, 6));
                            RemoteInputInjector.Button(button, down);
                        }
                        break;
                    case RemoteProtocol.TypeWheel:
                        if (message.Payload.Length >= 4)
                        {
                            RemoteInputInjector.Wheel(RemoteProtocol.ReadInt(message.Payload, 0));
                        }
                        break;
                    case RemoteProtocol.TypeKey:
                        if (message.Payload.Length >= 3)
                        {
                            var vk = (message.Payload[0] << 8) | message.Payload[1];
                            RemoteInputInjector.Key(vk, message.Payload[2] != 0);
                        }
                        break;
                    case RemoteProtocol.TypeClipboardText:
                        SetClipboardText(Encoding.UTF8.GetString(message.Payload));
                        break;
                    case RemoteProtocol.TypeClipboardImage:
                        SetClipboardImage(message.Payload);
                        break;
                    case RemoteProtocol.TypeFileOffer:
                        if (RemoteTransfer.TryParseOffer(message.Payload, out var offerId, out var offerName, out var offerLength))
                        {
                            _fileReceiver.Offer(offerId, offerName, offerLength);
                        }
                        break;
                    case RemoteProtocol.TypeFileChunk:
                        if (RemoteTransfer.TryParseChunk(message.Payload, out var chunkId, out var chunkOffset, out var chunkData))
                        {
                            _fileReceiver.Chunk(chunkId, chunkOffset, chunkData);
                        }
                        break;
                    case RemoteProtocol.TypeFileDone:
                        _fileReceiver.Done(RemoteTransfer.ParseId(message.Payload));
                        break;
                    case RemoteProtocol.TypeAudioControl:
                        _audioEnabled = message.Payload.Length > 0 && message.Payload[0] != 0;
                        break;
                    case RemoteProtocol.TypeStop:
                        return;
                }
            }
        }

        private void CaptureLoop(RemoteChannel channel)
        {
            var lastHash = 0;
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    int width;
                    int height;
                    var jpeg = RemoteScreenCapturer.CaptureJpeg(1600, 55, out width, out height);
                    var hash = ComputeHash(jpeg);
                    if (hash != lastHash)
                    {
                        lastHash = hash;
                        var payload = new byte[8 + jpeg.Length];
                        RemoteProtocol.WriteInt(payload, 0, width);
                        RemoteProtocol.WriteInt(payload, 4, height);
                        Buffer.BlockCopy(jpeg, 0, payload, 8, jpeg.Length);
                        channel.Write(RemoteProtocol.TypeScreen, payload);
                    }
                }
                catch
                {
                    return;
                }
                Thread.Sleep(110);
            }
        }

        private void ClipboardLoop(RemoteChannel channel)
        {
            var lastText = string.Empty;
            var lastImage = 0;
            var lastFiles = string.Empty;
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    if (_clipboardSync)
                    {
                        if (Clipboard.ContainsText())
                        {
                            var text = Clipboard.GetText();
                            if (!string.IsNullOrEmpty(text) && text != lastText)
                            {
                                lastText = text;
                                channel.Write(RemoteProtocol.TypeClipboardText, Encoding.UTF8.GetBytes(text));
                            }
                        }
                        if (Clipboard.ContainsImage())
                        {
                            var image = Clipboard.GetImage();
                            var png = RemoteTransfer.EncodeImage(image);
                            if (png != null)
                            {
                                var hash = ComputeHash(png);
                                if (hash != lastImage)
                                {
                                    lastImage = hash;
                                    channel.Write(RemoteProtocol.TypeClipboardImage, png);
                                }
                            }
                        }
                        if (Clipboard.ContainsFileDropList())
                        {
                            var list = Clipboard.GetFileDropList();
                            var paths = new List<string>();
                            foreach (string path in list)
                            {
                                if (!string.IsNullOrWhiteSpace(path))
                                {
                                    paths.Add(path);
                                }
                            }
                            var signature = string.Join("|", paths) + "|" + string.Join("|", paths.ConvertAll(File.GetLastWriteTimeUtc));
                            if (paths.Count > 0 && signature != lastFiles)
                            {
                                lastFiles = signature;
                                if (!(paths.Count == 1 && string.Equals(paths[0], _receivedFile, StringComparison.OrdinalIgnoreCase)))
                                {
                                    RemoteTransfer.SendFiles(paths, (type, payload) =>
                                        channel.Write(type, payload));
                                }
                            }
                        }
                    }
                }
                catch
                {
                }
                Thread.Sleep(800);
            }
        }

        private static void SetClipboardText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            var thread = new Thread(() =>
            {
                try
                {
                    Clipboard.SetText(text);
                }
                catch
                {
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
        }

        /// <summary>
        /// 会话状态轮询：全屏/演示焦点变化通知控制端，安全桌面时主动断开并把控制权交回本机；
        /// 同时按控制端开关启动/停止系统声音环回回传。
        /// </summary>
        private void StateLoop(RemoteChannel channel)
        {
            var lastFullscreen = -1;
            RemoteAudioCapture audio = null;
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    if (!ReferenceEquals(_channel, channel))
                    {
                        return;
                    }

                    try
                    {
                        if (NativeMethods.IsSecureDesktop())
                        {
                            channel.Write(RemoteProtocol.TypeSessionLocked,
                                Encoding.UTF8.GetBytes("被控端进入安全桌面（UAC/锁屏），输入已隔离，已自动返回本机"));
                            Thread.Sleep(200);
                            Raise("被控端处于安全桌面，已断开并返回本机");
                            CloseClient();
                            return;
                        }
                    }
                    catch
                    {
                    }

                    try
                    {
                        var fullscreen = NativeMethods.IsForegroundWindowFullscreen() ? 1 : 0;
                        if (fullscreen != lastFullscreen)
                        {
                            lastFullscreen = fullscreen;
                            channel.Write(RemoteProtocol.TypeFullscreen,
                                new[] { (byte)fullscreen });
                        }
                    }
                    catch
                    {
                    }

                    try
                    {
                        if (_audioEnabled && audio == null)
                        {
                            audio = new RemoteAudioCapture();
                            audio.DataAvailable += (s, payload) =>
                            {
                                try
                                {
                                    channel.Write(RemoteProtocol.TypeAudio, payload);
                                }
                                catch
                                {
                                }
                            };
                            audio.Failed += (s, message) => Raise("音频回传不可用：" + message);
                            audio.Start();
                        }
                        else if (!_audioEnabled && audio != null)
                        {
                            audio.Dispose();
                            audio = null;
                        }
                    }
                    catch
                    {
                    }

                    Thread.Sleep(800);
                }
            }
            finally
            {
                audio?.Dispose();
            }
        }

        private static void SetClipboardImage(byte[] png)
        {
            if (png == null || png.Length == 0)
            {
                return;
            }
            var thread = new Thread(() =>
            {
                try
                {
                    var image = RemoteTransfer.DecodeImage(png);
                    if (image != null)
                    {
                        Clipboard.SetImage(image);
                    }
                }
                catch
                {
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
        }

        private static void SetClipboardFiles(string[] paths)
        {
            if (paths == null || paths.Length == 0)
            {
                return;
            }
            var thread = new Thread(() =>
            {
                try
                {
                    var list = new StringCollection();
                    list.AddRange(paths);
                    Clipboard.SetFileDropList(list);
                }
                catch
                {
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
        }

        private static int ComputeHash(byte[] data)
        {
            unchecked
            {
                var hash = 17;
                for (var i = 0; i < data.Length; i += 97)
                {
                    hash = hash * 31 + data[i];
                }
                return hash;
            }
        }

        private void CloseClient()
        {
            RemoteChannel channel;
            SecureP2PTransport transport;
            TcpClient client;
            lock (_sync)
            {
                channel = _channel;
                transport = _transport;
                client = _client;
                _channel = null;
                _transport = null;
                _client = null;
            }
            try
            {
                channel?.Dispose();
            }
            catch
            {
            }
            try
            {
                transport?.Dispose();
            }
            catch
            {
            }
            try
            {
                client?.Close();
            }
            catch
            {
            }
        }

        private void InstallEscapeHook()
        {
            if (_hook != IntPtr.Zero)
            {
                return;
            }
            _hookProc = EscapeHookProc;
            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_KEYBOARD_LL,
                _hookProc,
                NativeMethods.GetModuleHandle(null),
                0);
        }

        private void UninstallEscapeHook()
        {
            if (_hook == IntPtr.Zero)
            {
                return;
            }
            try
            {
                NativeMethods.UnhookWindowsHookEx(_hook);
            }
            catch
            {
            }
            _hook = IntPtr.Zero;
            _hookProc = null;
        }

        private IntPtr EscapeHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                var isDown = wParam == (IntPtr)NativeMethods.WM_KEYDOWN || wParam == (IntPtr)NativeMethods.WM_SYSKEYDOWN;
                if (nCode >= 0 && isDown && _channel != null)
                {
                    var info = (NativeMethods.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam,
                        typeof(NativeMethods.KBDLLHOOKSTRUCT));
                    if (info.vkCode == 0x1B)
                    {
                        var now = Environment.TickCount;
                        if (now - _escapeWindowStart > 3000)
                        {
                            _escapeWindowStart = now;
                            _escapeCount = 0;
                        }
                        _escapeCount++;
                        if (_escapeCount >= 5)
                        {
                            _escapeCount = 0;
                            ThreadPool.QueueUserWorkItem(_ => EmergencyStop());
                        }
                    }
                }
            }
            catch
            {
            }
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        private void EmergencyStop()
        {
            Raise("检测到 Esc×5，已紧急停止远程会话");
            try
            {
                if (_channel != null)
                {
                    _channel.Write(RemoteProtocol.TypeStop, null);
                }
            }
            catch
            {
            }
            CloseClient();
        }

        private void Raise(string message)
        {
            StatusChanged?.Invoke(this, message);
        }
    }
}
