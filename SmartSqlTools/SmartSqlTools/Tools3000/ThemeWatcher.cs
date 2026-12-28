using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using SmartSqlTools.Tools3000.Search;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 系统主题实时监听，参考 PowerToys 的 ThemeManager：
    /// WM_SETTINGCHANGE(ImmersiveColorSet) + SystemEvents.UserPreferenceChanged 双通道，
    /// 去抖后只在明暗真正变化时通知监听者。
    /// </summary>
    public static class ThemeWatcher
    {
        private const int WmSettingChange = 0x001A;
        private static readonly object Sync = new object();
        private static HwndSource _source;
        private static DispatcherTimer _timer;
        private static bool _started;
        private static bool? _lastDark;

        public static event EventHandler<bool> Changed;

        public static bool IsDark => LauncherThemeHelper.IsSystemDark();

        public static void EnsureStarted()
        {
            lock (Sync)
            {
                if (_started)
                {
                    return;
                }
                _started = true;
                try
                {
                    SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
                }
                catch
                {
                }
                try
                {
                    // HWND_MESSAGE(-3)：只收消息的隐藏窗口，不进入任务栏。
                    _source = new HwndSource(0, 0, 0, 0, 0, "SmartSqlToolsThemeWatcher", new IntPtr(-3));
                    _source.AddHook(WndProc);
                }
                catch
                {
                    _source = null;
                }
                _timer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(220)
                };
                _timer.Tick += (s, e) =>
                {
                    _timer.Stop();
                    NotifyIfChanged();
                };
                _lastDark = IsDark;
            }
        }

        private static void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            Schedule();
        }

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmSettingChange)
            {
                var area = lParam == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(lParam) ?? string.Empty;
                if (area.Length == 0 ||
                    area.IndexOf("ImmersiveColorSet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    area.IndexOf("ImmersiveColorPolicyState", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Schedule();
                }
            }
            return IntPtr.Zero;
        }

        private static void Schedule()
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                return;
            }
            dispatcher.BeginInvoke(new Action(() =>
            {
                if (_timer == null)
                {
                    return;
                }
                _timer.Stop();
                _timer.Start();
            }), DispatcherPriority.Background);
        }

        private static void NotifyIfChanged()
        {
            var dark = IsDark;
            if (_lastDark == dark)
            {
                return;
            }
            _lastDark = dark;
            try
            {
                Changed?.Invoke(null, dark);
            }
            catch
            {
            }
        }
    }
}
