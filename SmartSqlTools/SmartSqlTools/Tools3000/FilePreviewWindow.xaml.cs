using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using SmartSqlTools.Helper;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// QuickLook 风格的空格键文件预览：图片、文本、docx，其余显示元数据。
    /// </summary>
    public partial class FilePreviewWindow : Window
    {
        private static readonly string[] ImageExtensions =
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"
        };

        private readonly string _path;

        public FilePreviewWindow(string path)
        {
            InitializeComponent();
            _path = path;
            Loaded += FilePreviewWindow_Loaded;
            PreviewKeyDown += FilePreviewWindow_PreviewKeyDown;
            Deactivated += FilePreviewWindow_Deactivated;
            MouseLeftButtonDown += FilePreviewWindow_MouseLeftButtonDown;
        }

        public static void ShowPreview(Window owner, string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                Oops.Oh("文件不存在，无法预览");
                return;
            }
            var window = new FilePreviewWindow(path) { Owner = null };
            window.Show();
            window.Activate();
        }

        private void FilePreviewWindow_Loaded(object sender, RoutedEventArgs e)
        {
            TextTitle.Text = Path.GetFileName(_path);
            TextSubTitle.Text = _path;
            try
            {
                Render();
            }
            catch (Exception ex)
            {
                ShowMeta("预览失败：" + ex.Message);
            }
        }

        private void Render()
        {
            var ext = (Path.GetExtension(_path) ?? string.Empty).ToLowerInvariant();
            if (ImageExtensions.Contains(ext))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bitmap.DecodePixelWidth = 1800;
                bitmap.UriSource = new Uri(_path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                ImgPreview.Source = bitmap;
                ImgPreview.Visibility = Visibility.Visible;
                TextHint.Text = $"图片 · {bitmap.PixelWidth} × {bitmap.PixelHeight} · 空格 / Esc 关闭 · Enter 打开";
                return;
            }

            if (ToolsContentIndexer.IsSupported(_path))
            {
                var text = ToolsContentIndexer.ReadPreviewText(_path, 256);
                if (string.IsNullOrEmpty(text))
                {
                    ShowMeta("文件为空或无法按文本解析。");
                    return;
                }
                TextPreview.Text = text;
                TextPreview.Visibility = Visibility.Visible;
                TextHint.Text = $"文本预览（最多 256 KB） · 空格 / Esc 关闭 · Enter 用默认程序打开";
                return;
            }

            ShowMeta("可以用系统默认程序打开该文件。");
        }

        private void ShowMeta(string reason)
        {
            var info = new FileInfo(_path);
            TextMeta.Text =
                $"{reason}\r\n\r\n" +
                $"路径：{_path}\r\n" +
                $"大小：{FormatSize(info.Length)}\r\n" +
                $"修改时间：{info.LastWriteTime:yyyy-MM-dd HH:mm:ss}\r\n" +
                $"类型：{(string.IsNullOrEmpty(info.Extension) ? "未知" : info.Extension)}\r\n\r\n" +
                "按 Enter 用系统默认程序打开。";
            MetaPanel.Visibility = Visibility.Visible;
        }

        private static string FormatSize(long size)
        {
            if (size < 1024) return size + " B";
            if (size < 1024 * 1024) return (size / 1024.0).ToString("0.0") + " KB";
            if (size < 1024L * 1024 * 1024) return (size / 1024.0 / 1024).ToString("0.0") + " MB";
            return (size / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
        }

        private void FilePreviewWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape || e.Key == Key.Space)
            {
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(_path) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    Oops.God("打开失败：" + ex.Message);
                }
                e.Handled = true;
            }
        }

        private void FilePreviewWindow_Deactivated(object sender, EventArgs e)
        {
            Close();
        }

        private void FilePreviewWindow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount >= 2)
            {
                Close();
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
