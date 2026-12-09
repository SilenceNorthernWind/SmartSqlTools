using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace SmartSqlTools.Tools3000.Capture
{
    /// <summary>
    /// 区域截图与图像处理。全部基于 GDI+（System.Drawing），不引入第三方图像库。
    /// </summary>
    public static class ScreenCaptureService
    {
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private delegate bool MonitorEnumProc(IntPtr handle, IntPtr hdc, ref MonitorRect rect, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;

        /// <summary>
        /// 等待选择层从屏幕上真正消失（录制 GIF 时使用）。
        /// </summary>
        private static void WaitForOverlayGone()
        {
            try
            {
                DwmFlush();
            }
            catch
            {
            }
            Thread.Sleep(120);
            try
            {
                DwmFlush();
            }
            catch
            {
            }
        }

        /// <summary>
        /// 最小化的窗口不能再作为 Owner，否则被拥有的弹窗会一起隐藏。
        /// </summary>
        private static bool CanOwn(Window owner)
        {
            return owner != null && owner.IsVisible && owner.WindowState != WindowState.Minimized;
        }

        /// <summary>
        /// 虚拟屏幕边界（与 Graphics.CopyFromScreen 使用同一套进程坐标）。
        /// </summary>
        public static Rectangle GetVirtualScreenBounds()
        {
            return new Rectangle(
                GetSystemMetrics(SM_XVIRTUALSCREEN),
                GetSystemMetrics(SM_YVIRTUALSCREEN),
                GetSystemMetrics(SM_CXVIRTUALSCREEN),
                GetSystemMetrics(SM_CYVIRTUALSCREEN));
        }

        /// <summary>
        /// 枚举所有物理/虚拟显示器边界，供远程多显示器布局使用。
        /// </summary>
        public static System.Collections.Generic.List<Rectangle> GetMonitorBounds()
        {
            var monitors = new System.Collections.Generic.List<Rectangle>();
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr handle, IntPtr hdc, ref MonitorRect rect, IntPtr data) =>
                {
                    monitors.Add(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
            }
            return monitors;
        }

        /// <summary>
        /// 冻结整个虚拟屏幕，供选择层显示与裁剪。
        /// </summary>
        public static Bitmap CaptureVirtualScreen()
        {
            var bounds = GetVirtualScreenBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                throw new InvalidOperationException("无法获取屏幕尺寸");
            }
            var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            try
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        /// <summary>
        /// 显示区域选择层并返回截取的位图；取消返回 null。
        /// </summary>
        public static Bitmap CaptureRegion(Window owner)
        {
            var bounds = GetVirtualScreenBounds();
            var screen = CaptureVirtualScreen();
            RegionSelectWindow window;
            try
            {
                window = new RegionSelectWindow(screen, bounds);
            }
            catch
            {
                screen.Dispose();
                throw;
            }
            if (CanOwn(owner))
            {
                window.Owner = owner;
            }
            var ok = window.ShowDialog();
            if (ok != true || window.Result == null)
            {
                return null;
            }
            return window.Result;
        }

        public static Bitmap CaptureRectangle(Rectangle rect)
        {
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return null;
            }
            var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
            }
            return bitmap;
        }

        /// <summary>
        /// 区域截图 -> 打开编辑窗口。
        /// </summary>
        public static void RunCaptureFlow(Window owner, string saveFolder)
        {
            var bitmap = CaptureRegion(owner);
            if (bitmap == null)
            {
                return;
            }
            var editor = new CaptureEditorWindow(owner, bitmap, saveFolder);
            editor.Show();
            editor.Activate();
        }

        /// <summary>
        /// 区域 GIF 录制。
        /// </summary>
        public static void RunGifFlow(Window owner, string saveFolder, int fps, int maxSeconds)
        {
            var bounds = GetVirtualScreenBounds();
            var screen = CaptureVirtualScreen();
            RegionSelectWindow window;
            try
            {
                window = new RegionSelectWindow(screen, bounds);
            }
            catch
            {
                screen.Dispose();
                throw;
            }
            if (CanOwn(owner))
            {
                window.Owner = owner;
            }
            var ok = window.ShowDialog();
            if (ok != true || window.SelectedRect.Width <= 0 || window.SelectedRect.Height <= 0)
            {
                return;
            }
            var rect = window.SelectedRect;
            WaitForOverlayGone();
            var recorder = new GifRecordWindow(rect, fps, maxSeconds, saveFolder);
            recorder.Show();
            recorder.Activate();
        }

        public static BitmapSource ToBitmapSource(Bitmap bitmap)
        {
            if (bitmap == null)
            {
                return null;
            }
            var handle = bitmap.GetHbitmap();
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                DeleteObject(handle);
            }
        }

        public static string SavePng(Bitmap bitmap, string folder, string prefix = "截图")
        {
            if (bitmap == null)
            {
                return null;
            }
            var dir = Tools3000ConfigService.ExpandPath(folder);
            if (string.IsNullOrWhiteSpace(dir))
            {
                dir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            }
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var path = Path.Combine(dir, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
            bitmap.Save(path, ImageFormat.Png);
            return path;
        }

        public static string SaveGif(string folder, string prefix = "录制")
        {
            var dir = Tools3000ConfigService.ExpandPath(folder);
            if (string.IsNullOrWhiteSpace(dir))
            {
                dir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            }
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return Path.Combine(dir, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}.gif");
        }

        /// <summary>
        /// 对指定矩形区域做马赛克（块平均），返回新位图。
        /// </summary>
        public static Bitmap Pixelate(Bitmap source, Rectangle rect, int blockSize = 12)
        {
            if (source == null)
            {
                return null;
            }
            var result = new Bitmap(source);
            rect.Intersect(new Rectangle(0, 0, result.Width, result.Height));
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return result;
            }
            blockSize = Math.Max(2, blockSize);

            var data = result.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                var stride = data.Stride;
                var bytes = new byte[stride * rect.Height];
                Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);

                for (var y = 0; y < rect.Height; y += blockSize)
                {
                    var bh = Math.Min(blockSize, rect.Height - y);
                    for (var x = 0; x < rect.Width; x += blockSize)
                    {
                        var bw = Math.Min(blockSize, rect.Width - x);
                        long a = 0, r = 0, g = 0, b = 0;
                        var count = bw * bh;
                        for (var by = 0; by < bh; by++)
                        {
                            var row = (y + by) * stride + x * 4;
                            for (var bx = 0; bx < bw; bx++)
                            {
                                b += bytes[row];
                                g += bytes[row + 1];
                                r += bytes[row + 2];
                                a += bytes[row + 3];
                                row += 4;
                            }
                        }
                        var ab = (byte)(a / count);
                        var rb = (byte)(r / count);
                        var gb = (byte)(g / count);
                        var bb = (byte)(b / count);
                        for (var by = 0; by < bh; by++)
                        {
                            var row = (y + by) * stride + x * 4;
                            for (var bx = 0; bx < bw; bx++)
                            {
                                bytes[row] = bb;
                                bytes[row + 1] = gb;
                                bytes[row + 2] = rb;
                                bytes[row + 3] = ab;
                                row += 4;
                            }
                        }
                    }
                }
                Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
            }
            finally
            {
                result.UnlockBits(data);
            }
            return result;
        }
    }
}
