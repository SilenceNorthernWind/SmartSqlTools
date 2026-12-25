using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace SmartSqlTools.Tools3000.Search
{
    /// <summary>
    /// 启动器明暗主题：跟随系统或手动指定，强调色取 Windows 个性化设置。
    /// </summary>
    public static class LauncherThemeHelper
    {
        public const string System = "System";
        public const string Light = "Light";
        public const string Dark = "Dark";

        public static bool ResolveIsDark(string setting)
        {
            switch ((setting ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "dark":
                    return true;
                case "light":
                    return false;
                default:
                    return IsSystemDark();
            }
        }

        public static bool IsSystemDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var value = key?.GetValue("AppsUseLightTheme");
                    if (value is int light)
                    {
                        return light == 0;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        public static Color GetAccentColor(bool dark)
        {
            var accent = Color.FromRgb(0x00, 0x67, 0xC0);
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if (key?.GetValue("AccentColor") is int value)
                    {
                        // AccentColor 是 0xAABBGGRR
                        accent = Color.FromRgb(
                            (byte)(value & 0xFF),
                            (byte)((value >> 8) & 0xFF),
                            (byte)((value >> 16) & 0xFF));
                    }
                }
            }
            catch
            {
            }

            if (!dark)
            {
                return accent;
            }

            // 深色主题下把强调色提亮，保证文字可读
            var luminance = (0.2126 * accent.R + 0.7152 * accent.G + 0.0722 * accent.B) / 255.0;
            if (luminance >= 0.55)
            {
                return accent;
            }
            return Blend(accent, Colors.White, 0.42);
        }

        public static void Apply(Window window, bool dark)
        {
            if (window == null)
            {
                return;
            }
            var accent = GetAccentColor(dark);
            var resources = window.Resources;
            resources["LauncherWindowBackground"] = Brush(dark ? "#F2202020" : "#F7FBFBFB");
            resources["LauncherWindowBorder"] = Brush(dark ? "#3A3A3A" : "#E1E4E8");
            resources["LauncherText"] = Brush(dark ? "#F3F3F3" : "#1B1B1B");
            resources["LauncherSubText"] = Brush(dark ? "#B4B4B4" : "#5F6368");
            resources["LauncherFaint"] = Brush(dark ? "#8A8A8A" : "#7A7A7A");
            resources["LauncherHover"] = Brush(dark ? "#2B2B2B" : "#EEF0F3");
            resources["LauncherSelection"] = Brush(dark ? "#343434" : "#E7EAEE");
            resources["LauncherChip"] = Brush(dark ? "#2A2A2A" : "#F0F2F4");
            resources["LauncherChipActive"] = Brush(dark ? "#3C3C3C" : "#FFFFFF");
            resources["LauncherChipBorder"] = Brush(dark ? "#3E3E3E" : "#DDE1E5");
            resources["LauncherKeycap"] = Brush(dark ? "#303030" : "#EDEFF2");
            resources["LauncherBadge"] = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x33 : (byte)0x1F, accent.R, accent.G, accent.B));
            resources["LauncherAccent"] = new SolidColorBrush(accent);
            resources["LauncherAccentTint"] = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x30 : (byte)0x1A, accent.R, accent.G, accent.B));
            resources["LauncherAccentText"] = Brushes.White;
            resources["LauncherHighlightBackground"] = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x38 : (byte)0x22, accent.R, accent.G, accent.B));
        }

        private static SolidColorBrush Brush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        private static Color Blend(Color from, Color to, double amount)
        {
            return Color.FromRgb(
                (byte)(from.R + (to.R - from.R) * amount),
                (byte)(from.G + (to.G - from.G) * amount),
                (byte)(from.B + (to.B - from.B) * amount));
        }
    }

    /// <summary>
    /// Win11 上的圆角/阴影窗口辅助：尽量用 DWM 原生圆角，失败时退回 WPF 自己画。
    /// </summary>
    public static class LauncherWindowVisuals
    {
        private const int DwmwaWindowCornerPreference = 33;

        public static void TryEnableRoundedCorners(Window window)
        {
            try
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero)
                {
                    return;
                }
                var preference = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
            }
            catch
            {
            }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
