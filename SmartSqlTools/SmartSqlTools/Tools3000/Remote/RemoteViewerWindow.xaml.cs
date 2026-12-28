using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SmartSqlTools.Helper;
using Point = System.Windows.Point;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 控制端窗口：显示被控端画面，把鼠标/键盘输入转发过去。
    /// </summary>
    public partial class RemoteViewerWindow : Window
    {
        private readonly string _host;
        private readonly int _port;
        private readonly string _psk;
        private readonly bool _requireApproval;
        private readonly bool _autoApproveTrusted;
        private readonly bool _kvmEdgeEnabled;
        private readonly GlobalHotkeyManager _stopHotkey = new GlobalHotkeyManager();
        private readonly GlobalHotkeyManager _kvmHotkey = new GlobalHotkeyManager();
        private RemoteControlClient _client;
        private RemoteKvmHook _kvmHook;
        private DispatcherTimer _watchdog;
        private bool _kvmActive;
        private bool _approvalShown;
        private bool _approvalRemember;
        private int _frameWidth;
        private int _frameHeight;
        private int _hostLeft;
        private int _hostTop;
        private int _hostWidth;
        private int _hostHeight;
        private int _lastHostX;
        private int _lastHostY;
        private bool _closing;
        private readonly List<System.Drawing.Rectangle> _monitors = new List<System.Drawing.Rectangle>();
        private readonly RemoteAudioPlayer _audioPlayer = new RemoteAudioPlayer();
        private int _lastEdgeSwitch;

        public RemoteViewerWindow(string host, int port, string psk, bool requireApproval = true,
            bool autoApproveTrusted = true, bool kvmEdgeEnabled = true)
        {
            InitializeComponent();
            _host = host;
            _port = port;
            _psk = psk;
            _requireApproval = requireApproval;
            _autoApproveTrusted = autoApproveTrusted;
            _kvmEdgeEnabled = kvmEdgeEnabled;
            Loaded += RemoteViewerWindow_Loaded;
            Closing += RemoteViewerWindow_Closing;
            PreviewKeyDown += RemoteViewerWindow_PreviewKeyDown;
            PreviewKeyUp += RemoteViewerWindow_PreviewKeyUp;
        }

        private void RemoteViewerWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _client = new RemoteControlClient();
                _client.FrameReceived += Client_FrameReceived;
                _client.HostInfoReceived += Client_HostInfoReceived;
                _client.ClipboardReceived += Client_ClipboardReceived;
                _client.ClipboardImageReceived += Client_ClipboardImageReceived;
                _client.FileReceived += Client_FileReceived;
                _client.FullscreenChanged += Client_FullscreenChanged;
                _client.MonitorLayoutReceived += Client_MonitorLayoutReceived;
                _client.SessionLocked += Client_SessionLocked;
                _client.AudioReceived += Client_AudioReceived;
                _client.StatusChanged += Client_StatusChanged;
                _client.ApprovalHandler = _requireApproval
                    ? (Func<RemoteApprovalInfo, bool>)HandleApproval
                    : null;

                _stopHotkey.HotkeyPressed += StopHotkey_HotkeyPressed;
                _stopHotkey.Attach(this);
                string error;
                if (!_stopHotkey.TryRegister("RemoteStop", "Ctrl+Alt+Q", out error))
                {
                    TextHint.Text += "（全局断开热键注册失败：" + error + "）";
                }

                _kvmHotkey.HotkeyPressed += KvmHotkey_HotkeyPressed;
                _kvmHotkey.Attach(this);
                string kvmError;
                if (!_kvmHotkey.TryRegister("RemoteKvm", "Ctrl+Alt+K", out kvmError))
                {
                    TextHint.Text += "（KVM 直控热键注册失败：" + kvmError + "）";
                }

                _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _watchdog.Tick += Watchdog_Tick;
                _watchdog.Start();
                ImgScreen.Focus();

                // TLS 握手与配对可能耗时，放到后台线程，避免卡住窗口。
                TextStatus.Text = "正在建立加密连接...";
                var client = _client;
                Task.Run(() =>
                {
                    try
                    {
                        client.Connect(_host, _port, _psk);
                        RememberConnectedHost();
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_closing)
                            {
                                return;
                            }
                            if (RemoteTrustStore.IsTrusted(client.RemoteFingerprint))
                            {
                                TextStatus.Text = "已连接 · 可信设备（" + _host + "），可一键直连";
                            }
                        }));
                    }
                    catch (Exception ex)
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_closing)
                            {
                                return;
                            }
                            TextStatus.Text = "连接失败：" + ex.Message;
                            Oops.God("连接失败：" + ex.Message);
                            Close();
                        }));
                    }
                });
            }
            catch (Exception ex)
            {
                Oops.God("连接失败：" + ex.Message);
                Close();
            }
        }

        /// <summary>
        /// 审批策略：可信设备直接放行（Oink 式配对后直控），否则弹窗核对验证码。
        /// </summary>
        private bool HandleApproval(RemoteApprovalInfo info)
        {
            if (info == null)
            {
                return false;
            }
            if (_autoApproveTrusted && RemoteTrustStore.IsTrusted(info.RemoteFingerprint))
            {
                info.Remember = false;
                return true;
            }
            _approvalShown = true;
            var allowed = ShowApprovalDialog(info);
            if (allowed)
            {
                _approvalRemember = info.Remember;
            }
            return allowed;
        }

        private bool ShowApprovalDialog(RemoteApprovalInfo info)
        {
            if (_closing)
            {
                return false;
            }
            return (bool)Dispatcher.Invoke(new Func<bool>(() =>
            {
                if (_closing)
                {
                    return false;
                }
                var dialog = new RemoteApprovalWindow(info) { Owner = this };
                return dialog.ShowDialog() == true;
            }));
        }

        private void RememberConnectedHost()
        {
            try
            {
                var client = _client;
                if (client == null || string.IsNullOrWhiteSpace(client.RemoteFingerprint))
                {
                    return;
                }
                if (RemoteTrustStore.IsTrusted(client.RemoteFingerprint))
                {
                    RemoteTrustStore.Touch(client.RemoteFingerprint, "viewer");
                    return;
                }
                if (_approvalShown && _approvalRemember)
                {
                    RemoteTrustStore.Remember(
                        client.RemoteFingerprint, _host, _host, _port, _psk, "viewer");
                }
            }
            catch
            {
            }
        }

        private void Client_FrameReceived(object sender, RemoteFrameEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var image = new BitmapImage();
                    using (var stream = new MemoryStream(e.Jpeg))
                    {
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.StreamSource = stream;
                        image.EndInit();
                    }
                    image.Freeze();
                    ImgScreen.Source = image;
                    _frameWidth = e.Width;
                    _frameHeight = e.Height;
                }
                catch
                {
                }
            }));
        }

        private void Client_HostInfoReceived(object sender, RemoteHostInfoEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _hostLeft = e.Left;
                _hostTop = e.Top;
                _hostWidth = e.Width;
                _hostHeight = e.Height;
                var secure = _client == null ? string.Empty
                    : $" · {_client.Cipher} · 验证码 {_client.VerificationCode}";
                TextStatus.Text = $"已连接 {_host}:{_port} · 被控屏 {e.Width}×{e.Height}{secure}";
            }));
        }

        private void Client_ClipboardReceived(object sender, string text)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ChkReceiveClipboard.IsChecked != true || string.IsNullOrEmpty(text))
                {
                    return;
                }
                try
                {
                    Clipboard.SetText(text);
                }
                catch
                {
                }
            }));
        }

        private void Client_ClipboardImageReceived(object sender, byte[] png)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ChkReceiveClipboard.IsChecked != true || png == null || png.Length == 0)
                {
                    return;
                }
                try
                {
                    var image = RemoteTransfer.DecodeImage(png);
                    if (image != null)
                    {
                        Clipboard.SetImage(image);
                        TextStatus.Text = "已接收被控端剪贴板图片";
                    }
                }
                catch
                {
                }
            }));
        }

        private void Client_FileReceived(object sender, string path)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TextStatus.Text = "已接收文件：" + path;
                if (ChkReceiveClipboard.IsChecked != true)
                {
                    return;
                }
                try
                {
                    // 收到文件后放入本机剪贴板，Ctrl+V 即可粘贴到资源管理器，行为与本地复制一致。
                    var list = new StringCollection();
                    list.Add(path);
                    Clipboard.SetFileDropList(list);
                }
                catch
                {
                }
            }));
        }

        private void Client_FullscreenChanged(object sender, bool fullscreen)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TextMonitor.Text = fullscreen
                    ? "被控端正在全屏/演示，键盘输入将直接交给前台全屏窗口。"
                    : BuildMonitorText();
                ImgScreen.Focus();
            }));
        }

        private void Client_MonitorLayoutReceived(object sender, List<System.Drawing.Rectangle> monitors)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _monitors.Clear();
                if (monitors != null)
                {
                    _monitors.AddRange(monitors.OrderBy(m => m.Left).ThenBy(m => m.Top));
                }
                TextMonitor.Text = BuildMonitorText();
            }));
        }

        private void Client_SessionLocked(object sender, string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TextStatus.Text = message;
                try
                {
                    Oops.God(message);
                }
                catch
                {
                }
                Close();
            }));
        }

        private void Client_AudioReceived(object sender, byte[] payload)
        {
            if (ChkAudio.IsChecked == true)
            {
                _audioPlayer.Play(payload);
            }
        }

        private string BuildMonitorText()
        {
            if (_monitors.Count == 0)
            {
                return "显示器：等待被控端布局...";
            }
            var parts = _monitors.Select((m, i) => $"#{i + 1} {m.Width}×{m.Height}@{m.Left},{m.Top}");
            var suffix = _monitors.Count > 1 ? "（鼠标移到画面左右边缘可切换）" : string.Empty;
            return "显示器 " + _monitors.Count + " 块：" + string.Join(" | ", parts) + suffix;
        }

        private void Client_StatusChanged(object sender, string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TextStatus.Text = message;
                if (_kvmActive &&
                    (message.StartsWith("连接中断", StringComparison.Ordinal) ||
                     message.StartsWith("发送失败", StringComparison.Ordinal) ||
                     message.StartsWith("被控端已停止", StringComparison.Ordinal)))
                {
                    StopKvm("连接已断开，已释放本机键鼠");
                }
            }));
        }

        private void StopHotkey_HotkeyPressed(object sender, string module)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_kvmActive)
                {
                    StopKvm("已通过 Ctrl+Alt+Q 释放本机键鼠，再按一次可断开连接");
                    Activate();
                    return;
                }
                Close();
            }));
        }

        private void KvmHotkey_HotkeyPressed(object sender, string module)
        {
            Dispatcher.BeginInvoke(new Action(ToggleKvm));
        }

        private void Watchdog_Tick(object sender, EventArgs e)
        {
            if (_kvmActive && (_client == null || !_client.IsConnected))
            {
                StopKvm("连接已断开，已释放本机键鼠");
                TextStatus.Text = "远程连接已断开";
            }
        }

        private void BtnSendClipboard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var files = new List<string>();
                    foreach (string path in Clipboard.GetFileDropList())
                    {
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            files.Add(path);
                        }
                    }
                    if (files.Count > 0)
                    {
                        SendPaths(files);
                        return;
                    }
                }
                if (Clipboard.ContainsImage())
                {
                    var png = RemoteTransfer.EncodeImage(Clipboard.GetImage());
                    if (png != null)
                    {
                        _client?.SendClipboardImage(png);
                        TextStatus.Text = "剪贴板图片已发送";
                        return;
                    }
                }
                if (Clipboard.ContainsText())
                {
                    _client?.SendClipboardText(Clipboard.GetText());
                    TextStatus.Text = "剪贴板已发送";
                }
            }
            catch (Exception ex)
            {
                TextStatus.Text = "发送剪贴板失败：" + ex.Message;
            }
        }

        private void BtnSendFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要发送到被控端的文件",
                Multiselect = true,
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) == true)
            {
                SendPaths(dialog.FileNames);
            }
        }

        private void BtnKvm_Click(object sender, RoutedEventArgs e)
        {
            ToggleKvm();
        }

        private void ToggleKvm()
        {
            if (_kvmActive)
            {
                StopKvm("已退出 KVM 直控，键鼠回到本机");
                return;
            }
            StartKvm();
        }

        private void StartKvm()
        {
            if (_client == null || !_client.IsConnected)
            {
                TextStatus.Text = "尚未连接，无法开启 KVM 直控";
                return;
            }
            if (_frameWidth <= 0 || _frameHeight <= 0 || _hostWidth <= 0 || _hostHeight <= 0)
            {
                TextStatus.Text = "正在等待被控端画面，稍后再试";
                return;
            }
            var hook = new RemoteKvmHook(_client)
            {
                Mapper = MapKvmPoint,
                UseEdgeRelease = _kvmEdgeEnabled
            };
            hook.ExitRequested += (s, args) =>
                Dispatcher.BeginInvoke(new Action(() => StopKvm("已通过 Ctrl+Alt+Q 释放本机键鼠")));
            hook.EdgeReleaseRequested += (s, args) =>
                Dispatcher.BeginInvoke(new Action(() => StopKvm("鼠标碰到本机屏幕边缘，已释放 KVM 直控")));
            string error;
            if (!hook.Start(out error))
            {
                hook.Dispose();
                TextStatus.Text = "KVM 启动失败：" + error;
                return;
            }
            _kvmHook = hook;
            _kvmActive = true;
            BtnKvm.Content = "退出直控 (Ctrl+Alt+Q)";
            TextStatus.Text = "KVM 直控中：键盘、鼠标按键与滚轮已转发到被控端，Ctrl+Alt+Q 释放";
            Topmost = true;
            Activate();
        }

        private void StopKvm(string message)
        {
            var hook = _kvmHook;
            _kvmHook = null;
            _kvmActive = false;
            if (hook != null)
            {
                try
                {
                    hook.Dispose();
                }
                catch
                {
                }
            }
            BtnKvm.Content = "直控键鼠 (Ctrl+Alt+K)";
            Topmost = false;
            if (!string.IsNullOrEmpty(message))
            {
                TextStatus.Text = message;
            }
        }

        /// <summary>
        /// 本机物理坐标 → 被控端虚拟桌面坐标。整个本机虚拟桌面等比映射到被控端所有显示器。
        /// </summary>
        private bool MapKvmPoint(int screenX, int screenY, out int hostX, out int hostY)
        {
            hostX = 0;
            hostY = 0;
            if (_hostWidth <= 0 || _hostHeight <= 0)
            {
                return false;
            }
            var rect = RemoteKvmHook.GetVirtualScreenRect();
            var width = Math.Max(1, rect.Right - rect.Left);
            var height = Math.Max(1, rect.Bottom - rect.Top);
            var rx = (screenX - rect.Left) / (double)Math.Max(1, width - 1);
            var ry = (screenY - rect.Top) / (double)Math.Max(1, height - 1);
            rx = Math.Max(0, Math.Min(1, rx));
            ry = Math.Max(0, Math.Min(1, ry));
            hostX = _hostLeft + (int)Math.Round(rx * Math.Max(1, _hostWidth - 1));
            hostY = _hostTop + (int)Math.Round(ry * Math.Max(1, _hostHeight - 1));
            return true;
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0)
            {
                return;
            }
            SendPaths(paths);
            e.Handled = true;
        }

        private void SendPaths(IEnumerable<string> paths)
        {
            var client = _client;
            if (client == null || !client.IsConnected)
            {
                TextStatus.Text = "未连接，无法发送文件";
                return;
            }
            var list = paths == null
                ? new List<string>()
                : paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            if (list.Count == 0)
            {
                return;
            }

            TextStatus.Text = "正在整理发送列表...";
            Task.Run(() =>
            {
                try
                {
                    client.SendFiles(list, progress =>
                    {
                        if (progress == null)
                        {
                            return;
                        }
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (progress.Total <= 0)
                            {
                                TextStatus.Text = "正在发送 " + progress.Name;
                                return;
                            }
                            var percent = Math.Min(100, progress.Sent * 100 / progress.Total);
                            TextStatus.Text = "发送 " + progress.Name + " · " + percent + "% · " +
                                              FormatSize(progress.Sent) + "/" + FormatSize(progress.Total) +
                                              " · " + progress.FileIndex + "/" + progress.FileCount;
                        }));
                    });
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        TextStatus.Text = "文件发送完成：" + list.Count + " 项";
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        TextStatus.Text = "发送文件失败：" + ex.Message;
                    }));
                }
            });
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024)
            {
                return bytes + " B";
            }
            if (bytes < 1024 * 1024)
            {
                return (bytes / 1024.0).ToString("0.0") + " KB";
            }
            if (bytes < 1024L * 1024 * 1024)
            {
                return (bytes / 1024.0 / 1024).ToString("0.0") + " MB";
            }
            return (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
        }

        private void ChkAudio_Changed(object sender, RoutedEventArgs e)
        {
            var enabled = ChkAudio.IsChecked == true;
            _client?.SendAudioControl(enabled);
            if (!enabled)
            {
                TextStatus.Text = "已关闭声音回传";
            }
        }

        private void BtnDisconnect_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private bool TryMapPoint(Point point, out int hostX, out int hostY)
        {
            double frameX;
            double frameY;
            return TryMapPoint(point, out hostX, out hostY, out frameX, out frameY);
        }

        private bool TryMapPoint(Point point, out int hostX, out int hostY, out double frameX, out double frameY)
        {
            hostX = 0;
            hostY = 0;
            frameX = 0;
            frameY = 0;
            if (_frameWidth <= 0 || _frameHeight <= 0)
            {
                return false;
            }
            var width = ImgScreen.ActualWidth;
            var height = ImgScreen.ActualHeight;
            if (width <= 0 || height <= 0)
            {
                return false;
            }
            var scale = Math.Min(width / _frameWidth, height / _frameHeight);
            var displayWidth = _frameWidth * scale;
            var displayHeight = _frameHeight * scale;
            var offsetX = (width - displayWidth) / 2;
            var offsetY = (height - displayHeight) / 2;
            if (point.X < offsetX || point.X > offsetX + displayWidth ||
                point.Y < offsetY || point.Y > offsetY + displayHeight)
            {
                return false;
            }
            frameX = (point.X - offsetX) / scale;
            frameY = (point.Y - offsetY) / scale;
            var hostW = _hostWidth > 0 ? _hostWidth : _frameWidth;
            var hostH = _hostHeight > 0 ? _hostHeight : _frameHeight;
            hostX = _hostLeft + (int)Math.Round(frameX / _frameWidth * hostW);
            hostY = _hostTop + (int)Math.Round(frameY / _frameHeight * hostH);
            return true;
        }

        private void ImgScreen_MouseMove(object sender, MouseEventArgs e)
        {
            if (_kvmActive)
            {
                return;
            }
            int x;
            int y;
            double frameX;
            double frameY;
            if (!TryMapPoint(e.GetPosition(ImgScreen), out x, out y, out frameX, out frameY))
            {
                return;
            }

            int edgeX;
            int edgeY;
            if (TryEdgeSwitch(frameX, frameY, x, y, out edgeX, out edgeY))
            {
                _lastHostX = edgeX;
                _lastHostY = edgeY;
                _client?.SendMouseMove(edgeX, edgeY);
                return;
            }

            if (x == _lastHostX && y == _lastHostY)
            {
                return;
            }
            _lastHostX = x;
            _lastHostY = y;
            _client?.SendMouseMove(x, y);
        }

        /// <summary>
        /// 鼠标碰到画面左右边缘时，把指针挪到被控端相邻显示器的对应位置，实现边缘切屏。
        /// </summary>
        private bool TryEdgeSwitch(double frameX, double frameY, int hostX, int hostY, out int targetX, out int targetY)
        {
            targetX = hostX;
            targetY = hostY;
            if (_monitors.Count < 2 || _frameWidth <= 0 || _frameHeight <= 0)
            {
                return false;
            }
            var current = FindMonitor(hostX, hostY);
            if (current == null)
            {
                return false;
            }
            var now = Environment.TickCount;
            if (unchecked(now - _lastEdgeSwitch) < 400)
            {
                return false;
            }
            const int margin = 2;
            double ratioY = frameY / _frameHeight;
            if (ratioY < 0)
            {
                ratioY = 0;
            }
            else if (ratioY > 1)
            {
                ratioY = 1;
            }

            if (frameX >= _frameWidth - margin)
            {
                // 到达虚拟桌面最右侧：循环到最左侧显示器，保持纵向比例。
                var leftmost = _monitors[0];
                foreach (var monitor in _monitors)
                {
                    if (monitor.Left < leftmost.Left)
                    {
                        leftmost = monitor;
                    }
                }
                targetX = leftmost.Left + 2;
                targetY = leftmost.Top + (int)Math.Round(ratioY * Math.Max(1, leftmost.Height - 1));
                _lastEdgeSwitch = now;
                return true;
            }
            if (frameX <= margin)
            {
                // 到达虚拟桌面最左侧：循环到最右侧显示器。
                var rightmost = _monitors[0];
                foreach (var monitor in _monitors)
                {
                    if (monitor.Right > rightmost.Right)
                    {
                        rightmost = monitor;
                    }
                }
                targetX = rightmost.Right - 3;
                targetY = rightmost.Top + (int)Math.Round(ratioY * Math.Max(1, rightmost.Height - 1));
                _lastEdgeSwitch = now;
                return true;
            }
            return false;
        }

        private System.Drawing.Rectangle? FindMonitor(int x, int y)
        {
            foreach (var monitor in _monitors)
            {
                if (monitor.Contains(x, y))
                {
                    return monitor;
                }
            }
            return null;
        }

        private void ImgScreen_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_kvmActive)
            {
                return;
            }
            ImgScreen.Focus();
            Keyboard.Focus(ImgScreen);
            ImgScreen.CaptureMouse();
            int x;
            int y;
            if (!TryMapPoint(e.GetPosition(ImgScreen), out x, out y))
            {
                return;
            }
            _lastHostX = x;
            _lastHostY = y;
            _client?.SendMouseButton(ToButton(e.ChangedButton), true, x, y);
            e.Handled = true;
        }

        private void ImgScreen_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_kvmActive)
            {
                return;
            }
            _client?.SendMouseButton(ToButton(e.ChangedButton), false, _lastHostX, _lastHostY);
            ImgScreen.ReleaseMouseCapture();
            e.Handled = true;
        }

        private void ImgScreen_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_kvmActive)
            {
                return;
            }
            _client?.SendWheel(e.Delta);
            e.Handled = true;
        }

        private static int ToButton(MouseButton button)
        {
            switch (button)
            {
                case MouseButton.Right:
                    return 2;
                case MouseButton.Middle:
                    return 3;
                default:
                    return 1;
            }
        }

        private void RemoteViewerWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_kvmActive || e.Key == Key.None || e.Key == Key.ImeProcessed)
            {
                return;
            }
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            _client?.SendKey(KeyInterop.VirtualKeyFromKey(key), true);
            e.Handled = true;
        }

        private void RemoteViewerWindow_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (_kvmActive || e.Key == Key.None || e.Key == Key.ImeProcessed)
            {
                return;
            }
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            _client?.SendKey(KeyInterop.VirtualKeyFromKey(key), false);
            e.Handled = true;
        }

        private void RemoteViewerWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_closing)
            {
                return;
            }
            _closing = true;
            StopKvm(null);
            if (_watchdog != null)
            {
                _watchdog.Stop();
                _watchdog.Tick -= Watchdog_Tick;
                _watchdog = null;
            }
            _kvmHotkey.HotkeyPressed -= KvmHotkey_HotkeyPressed;
            _kvmHotkey.Dispose();
            _stopHotkey.HotkeyPressed -= StopHotkey_HotkeyPressed;
            _stopHotkey.Dispose();
            _audioPlayer.Dispose();
            _client?.Dispose();
            _client = null;
        }
    }
}
