using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 屏幕抓取与 JPEG 压缩；限制宽度以降低带宽，保持宽高比。
    /// </summary>
    internal static class RemoteScreenCapturer
    {
        public static byte[] CaptureJpeg(int maxWidth, long quality, out int width, out int height)
        {
            width = 0;
            height = 0;
            using (var screen = Capture.ScreenCaptureService.CaptureVirtualScreen())
            {
                var scale = Math.Min(1.0, (double)maxWidth / Math.Max(1, screen.Width));
                var w = Math.Max(1, (int)Math.Round(screen.Width * scale));
                var h = Math.Max(1, (int)Math.Round(screen.Height * scale));
                width = w;
                height = h;
                using (var scaled = new Bitmap(w, h, PixelFormat.Format24bppRgb))
                {
                    using (var graphics = Graphics.FromImage(scaled))
                    {
                        graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        graphics.DrawImage(screen, 0, 0, w, h);
                    }
                    return EncodeJpeg(scaled, quality);
                }
            }
        }

        private static byte[] EncodeJpeg(Bitmap bitmap, long quality)
        {
            var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (codec == null)
            {
                using (var fallback = new MemoryStream())
                {
                    bitmap.Save(fallback, ImageFormat.Jpeg);
                    return fallback.ToArray();
                }
            }
            using (var parameters = new EncoderParameters(1))
            {
                parameters.Param[0] = new EncoderParameter(Encoder.Quality, Math.Max(20, Math.Min(95, quality)));
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, codec, parameters);
                    return stream.ToArray();
                }
            }
        }
    }
}
