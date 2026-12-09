using System;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using SmartSqlTools.Helper;

namespace SmartSqlTools.Tools3000.Capture
{
    /// <summary>
    /// 置顶贴图窗口：拖动移动，右键菜单复制/保存/关闭，Esc 关闭。
    /// </summary>
    public partial class PinWindow : Window
    {
        private readonly Bitmap _bitmap;

        public PinWindow(Bitmap bitmap)
        {
            InitializeComponent();
            _bitmap = bitmap;
            ImgPin.Source = ScreenCaptureService.ToBitmapSource(bitmap);
            PreviewKeyDown += PinWindow_PreviewKeyDown;
            Closed += (s, e) => _bitmap?.Dispose();
        }

        private void ImgPin_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount >= 2)
            {
                Close();
                return;
            }
            try
            {
                DragMove();
            }
            catch
            {
                // DragMove 在鼠标已释放时会抛异常，忽略即可
            }
        }

        private void ImgPin_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            PinMenu.PlacementTarget = ImgPin;
            PinMenu.IsOpen = true;
        }

        private void MenuCopy_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetImage(ScreenCaptureService.ToBitmapSource(_bitmap));
            Oops.Success("贴图已复制");
        }

        private void MenuSave_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "PNG 图片|*.png",
                FileName = $"贴图_{DateTime.Now:yyyyMMdd_HHmmss}.png"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }
            try
            {
                _bitmap.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
                Oops.Success("已保存：" + Path.GetFileName(dialog.FileName));
            }
            catch (Exception ex)
            {
                Oops.God("保存失败：" + ex.Message);
            }
        }

        private void MenuClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void PinWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        }
    }
}
