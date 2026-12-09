using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 一次剪贴板内容快照
    /// </summary>
    public sealed class ClipboardSnapshot
    {
        public string ContentType { get; set; }
        public string Content { get; set; }
        public string Preview { get; set; }
        public string Hash { get; set; }
    }

    /// <summary>
    /// 剪贴板监听：AddClipboardFormatListener + WM_CLIPBOARDUPDATE 窗口消息。
    /// </summary>
    public sealed class ClipboardWatcher : IDisposable
    {
        private IntPtr _hwnd;
        private HwndSource _source;
        private Dispatcher _dispatcher;
        private bool _attached;
        private Window _pendingWindow;
        private DateTime _suppressUntil = DateTime.MinValue;

        public event EventHandler<ClipboardSnapshot> Captured;

        public bool IsListening { get; private set; }

        public void Attach(Window window)
        {
            if (window == null || _attached || _pendingWindow != null)
            {
                return;
            }
            if (new WindowInteropHelper(window).Handle == IntPtr.Zero)
            {
                // 控件在窗口句柄创建前加载时，等 SourceInitialized 再挂接
                _pendingWindow = window;
                window.SourceInitialized += Window_SourceInitialized;
                return;
            }
            AttachCore(window);
        }

        private void Window_SourceInitialized(object sender, EventArgs e)
        {
            var window = _pendingWindow;
            if (window == null)
            {
                return;
            }
            _pendingWindow = null;
            window.SourceInitialized -= Window_SourceInitialized;
            Attach(window);
        }

        private void AttachCore(Window window)
        {
            _hwnd = new WindowInteropHelper(window).Handle;
            if (_hwnd == IntPtr.Zero)
            {
                return;
            }
            _dispatcher = window.Dispatcher;
            _source = HwndSource.FromHwnd(_hwnd);
            if (_source == null)
            {
                return;
            }
            _source.AddHook(WndProc);
            _attached = true;
        }

        public bool Start(out string error)
        {
            error = string.Empty;
            if (!_attached)
            {
                error = "窗口句柄未就绪";
                return false;
            }
            if (IsListening)
            {
                return true;
            }
            if (!NativeMethods.AddClipboardFormatListener(_hwnd))
            {
                error = "添加剪贴板监听失败";
                return false;
            }
            IsListening = true;
            return true;
        }

        public void Stop()
        {
            if (_attached && IsListening && _hwnd != IntPtr.Zero)
            {
                NativeMethods.RemoveClipboardFormatListener(_hwnd);
            }
            IsListening = false;
        }

        /// <summary>
        /// 自身复制内容时短暂抑制，避免回环
        /// </summary>
        public void SuppressFor(int milliseconds = 800)
        {
            _suppressUntil = DateTime.Now.AddMilliseconds(milliseconds);
        }

        public void Detach()
        {
            Stop();
            if (_source != null)
            {
                _source.RemoveHook(WndProc);
                _source = null;
            }
            _attached = false;
            _hwnd = IntPtr.Zero;
        }

        public void Dispose()
        {
            Detach();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_CLIPBOARDUPDATE && IsListening)
            {
                if (DateTime.Now >= _suppressUntil)
                {
                    TryCapture(0);
                }
            }
            return IntPtr.Zero;
        }

        private void TryCapture(int attempt)
        {
            try
            {
                var snapshot = ReadClipboard();
                if (snapshot != null)
                {
                    Captured?.Invoke(this, snapshot);
                }
            }
            catch (Exception)
            {
                // 剪贴板可能被其他进程占用，延迟重试
                if (attempt < 4 && _dispatcher != null)
                {
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                    timer.Tick += (s, e) =>
                    {
                        timer.Stop();
                        TryCapture(attempt + 1);
                    };
                    timer.Start();
                }
            }
        }

        private static ClipboardSnapshot ReadClipboard()
        {
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();
                if (string.IsNullOrEmpty(text))
                {
                    return null;
                }
                var preview = text.Replace("\r", " ").Replace("\n", " ").Trim();
                if (preview.Length > 120)
                {
                    preview = preview.Substring(0, 120) + "...";
                }
                return new ClipboardSnapshot
                {
                    ContentType = "Text",
                    Content = text,
                    Preview = preview,
                    Hash = HashUtil.Sha256(text)
                };
            }

            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                if (files == null || files.Count == 0)
                {
                    return null;
                }
                var list = new List<string>();
                foreach (var file in files)
                {
                    if (!string.IsNullOrWhiteSpace(file))
                    {
                        list.Add(file);
                    }
                }
                if (list.Count == 0)
                {
                    return null;
                }
                var content = string.Join(Environment.NewLine, list);
                return new ClipboardSnapshot
                {
                    ContentType = "Files",
                    Content = content,
                    Preview = list.Count == 1 ? list[0] : $"{list[0]} 等 {list.Count} 个文件",
                    Hash = HashUtil.Sha256(content)
                };
            }

            if (Clipboard.ContainsImage())
            {
                var image = Clipboard.GetImage();
                if (image == null)
                {
                    return null;
                }
                var bytes = EncodePng(image);
                var hash = HashUtil.Sha256(bytes);
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SmartSQL", "Tools3000", "clipimg");
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                var filePath = Path.Combine(dir, hash.Substring(0, 16) + ".png");
                if (!File.Exists(filePath))
                {
                    File.WriteAllBytes(filePath, bytes);
                }
                return new ClipboardSnapshot
                {
                    ContentType = "Image",
                    Content = filePath,
                    Preview = $"[图片] {image.PixelWidth} x {image.PixelHeight}",
                    Hash = hash
                };
            }
            return null;
        }

        private static byte[] EncodePng(BitmapSource image)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = new MemoryStream())
            {
                encoder.Save(stream);
                return stream.ToArray();
            }
        }
    }

    public static class HashUtil
    {
        public static string Sha256(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
            return Sha256(bytes);
        }

        public static string Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes ?? Array.Empty<byte>());
                var sb = new StringBuilder(hash.Length * 2);
                foreach (var b in hash)
                {
                    sb.Append(b.ToString("x2"));
                }
                return sb.ToString();
            }
        }
    }
}
