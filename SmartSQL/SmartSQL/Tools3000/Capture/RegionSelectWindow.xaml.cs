using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace SmartSqlTools.Tools3000.Capture
{
    /// <summary>
    /// 覆盖整个虚拟屏幕的区域选择层。
    /// 打开前先冻结整屏画面铺在窗口里，拖选后直接从这张位图裁剪，
    /// 因此不依赖分层窗口（AllowsTransparency）也不会把选择遮罩截进结果。
    /// </summary>
    public partial class RegionSelectWindow : Window
    {
        private readonly Bitmap _screen;
        private readonly Rectangle _screenBounds;
        private bool _dragging;
        private Point _startDip;
        private Rect _selection;

        /// <summary>
        /// 选择区域，坐标为与 Graphics.CopyFromScreen 一致的屏幕像素坐标。
        /// </summary>
        public Rectangle SelectedRect { get; private set; } = Rectangle.Empty;

        /// <summary>
        /// 从冻结画面中裁剪出来的结果，调用方负责 Dispose。
        /// </summary>
        public Bitmap Result { get; private set; }

        public RegionSelectWindow(Bitmap screen, Rectangle screenBounds)
        {
            InitializeComponent();
            _screen = screen;
            _screenBounds = screenBounds;
            BackImage.Source = ScreenCaptureService.ToBitmapSource(screen);
            Loaded += RegionSelectWindow_Loaded;
            PreviewKeyDown += RegionSelectWindow_PreviewKeyDown;
            Closed += RegionSelectWindow_Closed;
            Root.SizeChanged += (s, e) => UpdateDim();
            // 鼠标捕获必须挂在 Root 上：若捕获到 Window，后续 MouseMove / MouseLeftButtonUp
            // 会被直接投递给 Window，不再经过 Grid，拖选就完全没反应。
            Root.LostMouseCapture += Root_LostMouseCapture;
        }

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        /// <summary>
        /// 在窗口首次显示前确定位置与尺寸。放在 Loaded 里改尺寸会让首帧闪一下，
        /// 部分机器上还会出现窗口已经显示但仍按默认尺寸绘制、导致鼠标事件落在窗口外的现象。
        /// </summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyScreenBounds();
        }

        private void ApplyScreenBounds()
        {
            var scale = GetWindowScale();
            Left = _screenBounds.Left / scale;
            Top = _screenBounds.Top / scale;
            Width = Math.Max(1, _screenBounds.Width / scale);
            Height = Math.Max(1, _screenBounds.Height / scale);
            WindowState = WindowState.Normal;
        }

        private void RegionSelectWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Canvas.SetLeft(HintBox, 24);
            Canvas.SetTop(HintBox, 24);
            UpdateDim();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateDim();
                InvalidateVisual();
                Focus();
            }));
            Activate();
            Focus();
        }

        private double GetWindowScale()
        {
            var scale = 1.0;
            try
            {
                var handle = new WindowInteropHelper(this).Handle;
                var dpi = handle == IntPtr.Zero ? 0 : GetDpiForWindow(handle);
                if (dpi > 0)
                {
                    scale = dpi / 96.0;
                }
            }
            catch
            {
                scale = 1.0;
            }
            return scale <= 0 ? 1.0 : scale;
        }

        private void RegionSelectWindow_Closed(object sender, EventArgs e)
        {
            _screen?.Dispose();
        }

        private void UpdateDim()
        {
            var width = Math.Max(0, Root.ActualWidth);
            var height = Math.Max(0, Root.ActualHeight);
            var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
            group.Children.Add(new RectangleGeometry(new Rect(0, 0, width, height)));
            if (_dragging && _selection.Width > 0 && _selection.Height > 0)
            {
                group.Children.Add(new RectangleGeometry(_selection));
            }
            DimPath.Data = group;
        }

        private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_dragging)
            {
                return;
            }
            e.Handled = true;
            _dragging = true;
            _startDip = e.GetPosition(Root);

            _selection = new Rect(_startDip, new Size(0, 0));
            Selection.Visibility = Visibility.Visible;
            Canvas.SetLeft(Selection, _startDip.X);
            Canvas.SetTop(Selection, _startDip.Y);
            Selection.Width = 0;
            Selection.Height = 0;
            SizeBox.Visibility = Visibility.Collapsed;
            UpdateDim();
            Mouse.Capture(Root, CaptureMode.Element);
        }

        private void Root_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging)
            {
                return;
            }
            var current = e.GetPosition(Root);
            current.X = Math.Max(0, Math.Min(Root.ActualWidth, current.X));
            current.Y = Math.Max(0, Math.Min(Root.ActualHeight, current.Y));

            var x = Math.Min(_startDip.X, current.X);
            var y = Math.Min(_startDip.Y, current.Y);
            var w = Math.Abs(current.X - _startDip.X);
            var h = Math.Abs(current.Y - _startDip.Y);
            _selection = new Rect(x, y, w, h);

            Canvas.SetLeft(Selection, x);
            Canvas.SetTop(Selection, y);
            Selection.Width = w;
            Selection.Height = h;
            UpdateDim();

            var pixels = DipToPixels(_selection);
            SizeText.Text = $"{pixels.Width} × {pixels.Height}";
            SizeBox.Visibility = Visibility.Visible;
            Canvas.SetLeft(SizeBox, Math.Min(Math.Max(x + 8, 0), Math.Max(Root.ActualWidth - 90, 0)));
            Canvas.SetTop(SizeBox, Math.Max(y - 28, 0));
        }

        private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging)
            {
                return;
            }
            e.Handled = true;
            _dragging = false;
            Mouse.Capture(null);
            CommitSelection();
        }

        private void Root_LostMouseCapture(object sender, MouseEventArgs e)
        {
            // 拖拽中途被系统抢走捕获（Alt+Tab、UAC 弹窗等）时恢复状态，
            // 避免界面卡在“正在拖拽”却收不到任何鼠标事件。
            _dragging = false;
        }

        private void CommitSelection()
        {
            if (_selection.Width < 8 || _selection.Height < 8)
            {
                // 单击或误触时不关闭选择层，清空选区让用户重新拖，避免“点一下就退出”。
                ResetSelection();
                return;
            }

            var crop = DipToPixels(_selection);
            var sourceRect = new Rectangle(crop.X, crop.Y, crop.Width, crop.Height);
            sourceRect.Intersect(new Rectangle(0, 0, _screen.Width, _screen.Height));
            if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
            {
                ResetSelection();
                return;
            }

            Result = _screen.Clone(sourceRect, PixelFormat.Format32bppArgb);
            SelectedRect = new Rectangle(
                _screenBounds.Left + sourceRect.X,
                _screenBounds.Top + sourceRect.Y,
                sourceRect.Width,
                sourceRect.Height);
            DialogResult = true;
        }

        /// <summary>
        /// 把窗口内的 DIP 选区换算成冻结位图中的像素选区。
        /// 非 DPI 感知进程里两者相等；高 DPI 感知进程里按位图尺寸比例缩放。
        /// </summary>
        private Rectangle DipToPixels(Rect rect)
        {
            var scaleX = Root.ActualWidth > 0 ? _screen.Width / Root.ActualWidth : 1;
            var scaleY = Root.ActualHeight > 0 ? _screen.Height / Root.ActualHeight : 1;
            var x = (int)Math.Round(rect.X * scaleX);
            var y = (int)Math.Round(rect.Y * scaleY);
            var w = (int)Math.Round(rect.Width * scaleX);
            var h = (int)Math.Round(rect.Height * scaleY);
            return new Rectangle(x, y, Math.Max(0, w), Math.Max(0, h));
        }

        private void Root_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            CancelSelection();
        }

        private void RegionSelectWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelSelection();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (!_dragging && _selection.Width >= 8 && _selection.Height >= 8)
                {
                    CommitSelection();
                }
            }
        }

        private void ResetSelection()
        {
            _dragging = false;
            _selection = new Rect(0, 0, 0, 0);
            Selection.Visibility = Visibility.Collapsed;
            SizeBox.Visibility = Visibility.Collapsed;
            UpdateDim();
        }

        private void CancelSelection()
        {
            _dragging = false;
            SelectedRect = Rectangle.Empty;
            if (IsVisible)
            {
                DialogResult = false;
            }
        }
    }
}
