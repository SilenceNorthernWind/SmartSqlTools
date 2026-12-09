using System;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using SmartSqlTools.Helper;
using Point = System.Windows.Point;

namespace SmartSqlTools.Tools3000.Capture
{
    /// <summary>
    /// 截图编辑窗口：复制 / 保存 / 贴图 / 马赛克 / 撤销。
    /// </summary>
    public partial class CaptureEditorWindow : Window
    {
        private Bitmap _bitmap;
        private readonly Bitmap _original;
        private readonly string _defaultFolder;
        private bool _dragging;
        private Point _dragStart;
        private Point _dragCurrent;

        public CaptureEditorWindow(Window owner, Bitmap bitmap, string defaultFolder)
        {
            InitializeComponent();
            if (owner != null && owner.IsVisible && owner.WindowState != WindowState.Minimized)
            {
                Owner = owner;
            }
            _bitmap = bitmap;
            _original = new Bitmap(bitmap);
            _defaultFolder = defaultFolder;
            Loaded += CaptureEditorWindow_Loaded;
            PreviewKeyDown += CaptureEditorWindow_PreviewKeyDown;
            Closed += (s, e) =>
            {
                _bitmap?.Dispose();
                _original?.Dispose();
            };
        }

        private void CaptureEditorWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Title = $"截图编辑 · {_bitmap.Width} × {_bitmap.Height}";
            RefreshPreview();
            Activate();
        }

        private void RefreshPreview()
        {
            ImgPreview.Source = ScreenCaptureService.ToBitmapSource(_bitmap);
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetImage(ScreenCaptureService.ToBitmapSource(_bitmap));
            Oops.Success("已复制到剪贴板");
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "PNG 图片|*.png",
                FileName = $"截图_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                InitialDirectory = Directory.Exists(Tools3000ConfigService.ExpandPath(_defaultFolder))
                    ? Tools3000ConfigService.ExpandPath(_defaultFolder)
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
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

        private void BtnPin_Click(object sender, RoutedEventArgs e)
        {
            // 贴图窗口持有独立副本，避免编辑窗口关闭后位图被释放
            new PinWindow(new Bitmap(_bitmap)).Show();
        }

        private void BtnUndo_Click(object sender, RoutedEventArgs e)
        {
            var restored = new Bitmap(_original);
            _bitmap?.Dispose();
            _bitmap = restored;
            RefreshPreview();
            TextHint.Text = "已撤销全部马赛克。";
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void MosaicCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ChkMosaic.IsChecked != true)
            {
                return;
            }
            _dragging = true;
            _dragStart = e.GetPosition(MosaicCanvas);
            _dragCurrent = _dragStart;
            DrawMosaicRect();
            MosaicRect.Visibility = Visibility.Visible;
            MosaicCanvas.CaptureMouse();
        }

        private void MosaicCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging)
            {
                return;
            }
            _dragCurrent = e.GetPosition(MosaicCanvas);
            DrawMosaicRect();
        }

        private void MosaicCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging)
            {
                return;
            }
            _dragging = false;
            MosaicCanvas.ReleaseMouseCapture();
            MosaicRect.Visibility = Visibility.Collapsed;

            var start = ToBitmapPoint(_dragStart);
            var end = ToBitmapPoint(_dragCurrent);
            if (!start.HasValue || !end.HasValue)
            {
                return;
            }
            var x = Math.Min(start.Value.X, end.Value.X);
            var y = Math.Min(start.Value.Y, end.Value.Y);
            var w = Math.Abs(end.Value.X - start.Value.X);
            var h = Math.Abs(end.Value.Y - start.Value.Y);
            if (w < 2 || h < 2)
            {
                return;
            }
            var pixelated = ScreenCaptureService.Pixelate(_bitmap, new Rectangle((int)x, (int)y, (int)w, (int)h));
            if (pixelated != null && !ReferenceEquals(pixelated, _bitmap))
            {
                _bitmap.Dispose();
            }
            _bitmap = pixelated;
            RefreshPreview();
            TextHint.Text = "已对选中区域打码。";
        }

        private void DrawMosaicRect()
        {
            var x = Math.Min(_dragStart.X, _dragCurrent.X);
            var y = Math.Min(_dragStart.Y, _dragCurrent.Y);
            Canvas.SetLeft(MosaicRect, x);
            Canvas.SetTop(MosaicRect, y);
            MosaicRect.Width = Math.Abs(_dragCurrent.X - _dragStart.X);
            MosaicRect.Height = Math.Abs(_dragCurrent.Y - _dragStart.Y);
        }

        private Point? ToBitmapPoint(Point point)
        {
            var hostWidth = MosaicCanvas.ActualWidth;
            var hostHeight = MosaicCanvas.ActualHeight;
            if (hostWidth <= 0 || hostHeight <= 0)
            {
                return null;
            }
            var scale = Math.Min(hostWidth / _bitmap.Width, hostHeight / _bitmap.Height);
            var displayWidth = _bitmap.Width * scale;
            var displayHeight = _bitmap.Height * scale;
            var offsetX = (hostWidth - displayWidth) / 2;
            var offsetY = (hostHeight - displayHeight) / 2;

            var x = (int)Math.Round((point.X - offsetX) / scale);
            var y = (int)Math.Round((point.Y - offsetY) / scale);
            if (x < 0 || y < 0 || x > _bitmap.Width || y > _bitmap.Height)
            {
                return null;
            }
            return new Point(x, y);
        }

        private void CaptureEditorWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                BtnCopy_Click(null, null);
                e.Handled = true;
            }
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                BtnSave_Click(null, null);
                e.Handled = true;
            }
        }
    }
}
