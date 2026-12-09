using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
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
        private readonly GlobalHotkeyManager _stopHotkey = new GlobalHotkeyManager();
        private RemoteControlClient _client;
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

        public RemoteViewerWindow(string host, int port, string psk, bool requireApproval = true)
        {
            InitializeComponent();
            _host = host;
            _port = port;
            _psk = psk;
            _requireApproval = requireApproval;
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
                _client.ApprovalHandler = _requireApproval ? (Func<RemoteApprovalInfo, bool>)ShowApprovalDialog : null;

                _stopHotkey.HotkeyPressed += StopHotkey_HotkeyPressed;
                _stopHotkey.Attach(this);
                string error;
                if (!_stopHotkey.TryRegister("RemoteStop", "Ctrl+Alt+Q", out error))
                {
                    TextHint.Text += "（全局返回热键注册失败：" + error + "）";
                }
                ImgScreen.Focus();

                // TLS 握手与配对可能耗时，放到后台线程，避免卡住窗口。
                TextStatus.Text = "正在建立加密连接...";
                var client = _client;
                Task.Run(() =>
                {
                    try
                    {
                        client.Connect(_host, _port, _psk);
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
            }));
        }

        private void StopHotkey_HotkeyPressed(object sender, string module)
        {
            Dispatcher.BeginInvoke(new Action(Close));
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
                        _client?.SendFiles(files);
                        TextStatus.Text = "剪贴板文件已发送：" + files.Count + " 个";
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
                try
                {
                    _client?.SendFiles(dialog.FileNames);
                    TextStatus.Text = "已发送 " + dialog.FileNames.Length + " 个文件";
                }
                catch (Exception ex)
                {
                    TextStatus.Text = "发送文件失败：" + ex.Message;
                }
            }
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
            _client?.SendMouseButton(ToButton(e.ChangedButton), false, _lastHostX, _lastHostY);
            ImgScreen.ReleaseMouseCapture();
            e.Handled = true;
        }

        private void ImgScreen_MouseWheel(object sender, MouseWheelEventArgs e)
        {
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
            if (e.Key == Key.None || e.Key == Key.ImeProcessed)
            {
                return;
            }
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            _client?.SendKey(KeyInterop.VirtualKeyFromKey(key), true);
            e.Handled = true;
        }

        private void RemoteViewerWindow_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.None || e.Key == Key.ImeProcessed)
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
            _stopHotkey.HotkeyPressed -= StopHotkey_HotkeyPressed;
            _stopHotkey.Dispose();
            _audioPlayer.Dispose();
            _client?.Dispose();
            _client = null;
        }
    }
}
