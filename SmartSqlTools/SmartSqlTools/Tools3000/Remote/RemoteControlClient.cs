using System;
using System.IO;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SmartSqlTools.Tools3000.Remote
{
    public sealed class RemoteFrameEventArgs : EventArgs
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public byte[] Jpeg { get; set; }
    }

    public sealed class RemoteHostInfoEventArgs : EventArgs
    {
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    /// <summary>
    /// 控制端：SecureP2PTransport（TLS 优先，PSK-AES 降级）配对，接收屏幕帧并发送输入/剪贴板消息。
    /// 连接建立后在加密通道内完成双向审批。
    /// </summary>
    public sealed class RemoteControlClient : IDisposable
    {
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private SecureP2PTransport _transport;
        private RemoteChannel _channel;
        private volatile bool _connected;

        /// <summary>
        /// 审批回调：返回 true 允许本次连接。为 null 时自动放行（用于免审批模式）。
        /// </summary>
        public Func<RemoteApprovalInfo, bool> ApprovalHandler { get; set; }

        /// <summary>本次会话的 6 位验证码，应与被控端一致。</summary>
        public string VerificationCode { get; private set; }

        /// <summary>传输加密方式描述。</summary>
        public string Cipher { get; private set; }

        /// <summary>对端身份公钥指纹。</summary>
        public string RemoteFingerprint { get; private set; }

        public event EventHandler<RemoteFrameEventArgs> FrameReceived;
        public event EventHandler<RemoteHostInfoEventArgs> HostInfoReceived;
        public event EventHandler<string> ClipboardReceived;
        public event EventHandler<byte[]> ClipboardImageReceived;
        public event EventHandler<string> FileReceived;
        public event EventHandler<bool> FullscreenChanged;
        public event EventHandler<System.Collections.Generic.List<System.Drawing.Rectangle>> MonitorLayoutReceived;
        public event EventHandler<string> SessionLocked;
        public event EventHandler<byte[]> AudioReceived;
        public event EventHandler<string> StatusChanged;

        private readonly RemoteTransfer.FileReceiver _fileReceiver;

        public RemoteControlClient()
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads", "SmartSqlTools接收");
            _fileReceiver = new RemoteTransfer.FileReceiver(folder);
            _fileReceiver.FileReceived += (s, path) => FileReceived?.Invoke(this, path);
        }

        public bool IsConnected => _connected;

        public void Connect(string host, int port, string psk)
        {
            if (_connected)
            {
                return;
            }

            _transport = SecureP2PTransport.Connect(host, port, psk, TimeSpan.FromSeconds(20));
            _channel = _transport.CreateChannel();
            VerificationCode = _transport.VerificationCode;
            Cipher = _transport.Cipher;
            RemoteFingerprint = _transport.RemoteFingerprint;

            var approval = new RemoteApprovalInfo
            {
                Role = "viewer",
                Peer = host + ":" + port,
                VerificationCode = VerificationCode,
                RemoteFingerprint = RemoteFingerprint,
                Cipher = Cipher
            };
            var handler = ApprovalHandler;
            var allow = handler == null || SafeApprove(handler, approval);

            // 双向审批：双方先各自发送决定，再读取对方决定；全部允许才建立会话。
            _channel.Write(RemoteProtocol.TypeApprovalResult, new[] { (byte)(allow ? 1 : 0) });
            var peer = _channel.Read();
            var peerAllowed = peer != null &&
                              peer.Type == RemoteProtocol.TypeApprovalResult &&
                              peer.Payload.Length > 0 &&
                              peer.Payload[0] != 0;
            if (!allow || !peerAllowed)
            {
                CleanupTransport();
                throw new AuthenticationException(!allow ? "本机拒绝远程连接" : "对方拒绝了连接请求");
            }

            _connected = true;
            Raise($"已连接 {host}:{port} · {Cipher} · 验证码 {VerificationCode}");
            Task.Run(() => ReceiveLoop(_cts.Token));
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

        private void ReceiveLoop(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var message = _channel?.Read();
                    if (message == null)
                    {
                        break;
                    }
                    switch (message.Type)
                    {
                        case RemoteProtocol.TypeScreen:
                            if (message.Payload.Length >= 8)
                            {
                                var frame = new RemoteFrameEventArgs
                                {
                                    Width = RemoteProtocol.ReadInt(message.Payload, 0),
                                    Height = RemoteProtocol.ReadInt(message.Payload, 4),
                                    Jpeg = new byte[message.Payload.Length - 8]
                                };
                                Buffer.BlockCopy(message.Payload, 8, frame.Jpeg, 0, frame.Jpeg.Length);
                                FrameReceived?.Invoke(this, frame);
                            }
                            break;
                        case RemoteProtocol.TypeHostInfo:
                            if (message.Payload.Length >= 16)
                            {
                                HostInfoReceived?.Invoke(this, new RemoteHostInfoEventArgs
                                {
                                    Left = RemoteProtocol.ReadInt(message.Payload, 0),
                                    Top = RemoteProtocol.ReadInt(message.Payload, 4),
                                    Width = RemoteProtocol.ReadInt(message.Payload, 8),
                                    Height = RemoteProtocol.ReadInt(message.Payload, 12)
                                });
                            }
                            break;
                        case RemoteProtocol.TypeClipboardText:
                            ClipboardReceived?.Invoke(this, Encoding.UTF8.GetString(message.Payload));
                            break;
                        case RemoteProtocol.TypeClipboardImage:
                            ClipboardImageReceived?.Invoke(this, message.Payload);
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
                        case RemoteProtocol.TypeFullscreen:
                            FullscreenChanged?.Invoke(this, message.Payload.Length > 0 && message.Payload[0] != 0);
                            break;
                        case RemoteProtocol.TypeMonitorLayout:
                            MonitorLayoutReceived?.Invoke(this, RemoteTransfer.ParseMonitorLayout(message.Payload));
                            break;
                        case RemoteProtocol.TypeSessionLocked:
                            SessionLocked?.Invoke(this, message.Payload.Length > 0
                                ? Encoding.UTF8.GetString(message.Payload)
                                : "被控端处于安全桌面");
                            return;
                        case RemoteProtocol.TypeAudio:
                            AudioReceived?.Invoke(this, message.Payload);
                            break;
                        case RemoteProtocol.TypeStop:
                            Raise("被控端已停止会话");
                            return;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    Raise("连接中断：" + ex.Message);
                }
            }
            finally
            {
                _connected = false;
            }
        }

        public void SendMouseMove(int x, int y)
        {
            var payload = new byte[8];
            RemoteProtocol.WriteInt(payload, 0, x);
            RemoteProtocol.WriteInt(payload, 4, y);
            Send(RemoteProtocol.TypeMouseMove, payload);
        }

        public void SendMouseButton(int button, bool down, int x, int y)
        {
            var payload = new byte[10];
            payload[0] = (byte)button;
            payload[1] = (byte)(down ? 1 : 0);
            RemoteProtocol.WriteInt(payload, 2, x);
            RemoteProtocol.WriteInt(payload, 6, y);
            Send(RemoteProtocol.TypeMouseButton, payload);
        }

        public void SendWheel(int delta)
        {
            var payload = new byte[4];
            RemoteProtocol.WriteInt(payload, 0, delta);
            Send(RemoteProtocol.TypeWheel, payload);
        }

        public void SendKey(int virtualKey, bool down)
        {
            var payload = new byte[3];
            payload[0] = (byte)((virtualKey >> 8) & 0xFF);
            payload[1] = (byte)(virtualKey & 0xFF);
            payload[2] = (byte)(down ? 1 : 0);
            Send(RemoteProtocol.TypeKey, payload);
        }

        public void SendClipboardText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            Send(RemoteProtocol.TypeClipboardText, Encoding.UTF8.GetBytes(text));
        }

        public void SendClipboardImage(byte[] png)
        {
            if (png == null || png.Length == 0)
            {
                return;
            }
            Send(RemoteProtocol.TypeClipboardImage, png);
        }

        public void SendFiles(System.Collections.Generic.IEnumerable<string> paths)
        {
            RemoteTransfer.SendFiles(paths, Send);
        }

        public void SendFiles(System.Collections.Generic.IEnumerable<string> paths,
            Action<RemoteTransfer.SendProgress> progress)
        {
            RemoteTransfer.SendFiles(paths, Send, progress);
        }

        public void SendAudioControl(bool enable)
        {
            Send(RemoteProtocol.TypeAudioControl, new[] { enable ? (byte)1 : (byte)0 });
        }

        public void SendStop()
        {
            Send(RemoteProtocol.TypeStop, null);
        }

        private void Send(byte type, byte[] payload)
        {
            var channel = _channel;
            if (!_connected || channel == null)
            {
                return;
            }
            try
            {
                channel.Write(type, payload);
            }
            catch (Exception ex)
            {
                _connected = false;
                Raise("发送失败：" + ex.Message);
            }
        }

        public void Disconnect()
        {
            if (_channel == null && _transport == null)
            {
                return;
            }
            try
            {
                SendStop();
            }
            catch
            {
            }
            _connected = false;
            try
            {
                _cts.Cancel();
            }
            catch
            {
            }
            CleanupTransport();
        }

        private void CleanupTransport()
        {
            var channel = _channel;
            var transport = _transport;
            _channel = null;
            _transport = null;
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
        }

        public void Dispose()
        {
            Disconnect();
            _fileReceiver.Dispose();
        }

        private void Raise(string message)
        {
            StatusChanged?.Invoke(this, message);
        }
    }
}
