using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using SmartSqlTools.Helper;

namespace SmartSqlTools.Tools3000.Capture
{
    /// <summary>
    /// 区域 GIF 录制：按固定帧率抓取屏幕，停止后用 GIF89a 编码保存。
    /// </summary>
    public partial class GifRecordWindow : Window
    {
        private readonly Rectangle _rect;
        private readonly int _fps;
        private readonly int _maxFrames;
        private readonly string _saveFolder;
        private readonly List<GifFrame> _frames = new List<GifFrame>();
        private readonly DispatcherTimer _timer;
        private bool _encoding;

        public GifRecordWindow(Rectangle rect, int fps, int maxSeconds, string saveFolder)
        {
            InitializeComponent();
            _rect = rect;
            _fps = Math.Min(30, Math.Max(2, fps));
            _maxFrames = Math.Max(1, _fps * Math.Max(1, maxSeconds));
            _saveFolder = saveFolder;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000.0 / _fps) };
            _timer.Tick += Timer_Tick;
            Loaded += GifRecordWindow_Loaded;
            Closed += GifRecordWindow_Closed;
        }

        private void GifRecordWindow_Loaded(object sender, RoutedEventArgs e)
        {
            PositionNearRegion();
            CaptureOne();
            _timer.Start();
            UpdateStatus();
        }

        private void PositionNearRegion()
        {
            var scaleX = 1.0;
            var scaleY = 1.0;
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
            {
                var matrix = source.CompositionTarget.TransformFromDevice;
                scaleX = matrix.M11;
                scaleY = matrix.M22;
            }
            var left = _rect.Left * scaleX;
            var top = _rect.Top * scaleY - (ActualHeight > 0 ? ActualHeight + 12 : 108);
            if (top < SystemParameters.VirtualScreenTop)
            {
                top = _rect.Bottom * scaleY + 12;
            }
            // 多显示器时虚拟屏幕原点可能为负数，不要强行夹到 0
            var minLeft = SystemParameters.VirtualScreenLeft;
            var minTop = SystemParameters.VirtualScreenTop;
            var maxLeft = minLeft + SystemParameters.VirtualScreenWidth - 260;
            var maxTop = minTop + SystemParameters.VirtualScreenHeight - 120;
            Left = Math.Max(minLeft, Math.Min(left, Math.Max(minLeft, maxLeft)));
            Top = Math.Max(minTop, Math.Min(top, Math.Max(minTop, maxTop)));
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            if (_frames.Count >= _maxFrames)
            {
                StopAndSave();
                return;
            }
            CaptureOne();
            UpdateStatus();
        }

        private void CaptureOne()
        {
            try
            {
                using (var bitmap = ScreenCaptureService.CaptureRectangle(_rect))
                {
                    if (bitmap == null)
                    {
                        return;
                    }
                    var frame = GifFrame.FromBitmap(bitmap);
                    if (frame != null)
                    {
                        _frames.Add(frame);
                    }
                }
            }
            catch
            {
                // 单帧抓取失败时继续录制
            }
        }

        private void UpdateStatus()
        {
            var seconds = _frames.Count / (double)_fps;
            TextStatus.Text = $"录制中 {seconds:0.0}s / {_maxFrames / (double)_fps:0.0}s · {_frames.Count} 帧 · {_rect.Width}×{_rect.Height}";
        }

        private async void StopAndSave()
        {
            if (_encoding)
            {
                return;
            }
            _encoding = true;
            _timer.Stop();
            if (_frames.Count == 0)
            {
                Close();
                return;
            }

            TextStatus.Text = $"正在编码 {_frames.Count} 帧...";
            var frames = new List<GifFrame>(_frames);
            var delay = Math.Max(2, (int)Math.Round(100.0 / _fps));
            var path = ScreenCaptureService.SaveGif(_saveFolder);
            try
            {
                await Task.Run(() => GifEncoder.Save(path, frames, delay));
                Oops.Success("GIF 已保存：" + Path.GetFileName(path));
                Process.Start("explorer.exe", $"/select,\"{path}\"");
                Close();
            }
            catch (Exception ex)
            {
                _encoding = false;
                TextStatus.Text = "编码失败：" + ex.Message;
                Oops.God("GIF 编码失败：" + ex.Message);
            }
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            StopAndSave();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            _timer.Stop();
            Close();
        }

        private void GifRecordWindow_Closed(object sender, EventArgs e)
        {
            _timer.Stop();
            _frames.Clear();
        }
    }
}
