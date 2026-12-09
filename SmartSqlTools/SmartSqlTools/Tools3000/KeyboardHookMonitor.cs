using System;
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace SmartSqlTools.Tools3000
{
    public sealed class KeyCapturedEventArgs : EventArgs
    {
        public DateTime Time { get; set; }
        public string KeyName { get; set; }
        public string WindowTitle { get; set; }
    }

    /// <summary>
    /// 低级键盘钩子（WH_KEYBOARD_LL）。默认关闭，仅内存记录，不落盘。
    /// </summary>
    public sealed class KeyboardHookMonitor : IDisposable
    {
        private IntPtr _hook = IntPtr.Zero;
        private NativeMethods.LowLevelKeyboardProc _proc;

        public event EventHandler<KeyCapturedEventArgs> KeyCaptured;

        public bool IsRunning => _hook != IntPtr.Zero;

        public bool Start(out string error)
        {
            error = string.Empty;
            if (IsRunning)
            {
                return true;
            }
            try
            {
                _proc = HookCallback;
                _hook = NativeMethods.SetWindowsHookEx(
                    NativeMethods.WH_KEYBOARD_LL,
                    _proc,
                    NativeMethods.GetModuleHandle(null),
                    0);
                if (_hook == IntPtr.Zero)
                {
                    error = $"安装键盘钩子失败，错误码 {Marshal.GetLastWin32Error()}";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                _hook = IntPtr.Zero;
                return false;
            }
        }

        public void Stop()
        {
            if (_hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            Stop();
            _proc = null;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var message = wParam.ToInt32();
                if (message == NativeMethods.WM_KEYDOWN || message == NativeMethods.WM_SYSKEYDOWN)
                {
                    var data = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                    const uint injected = 0x10;
                    if ((data.flags & injected) == 0)
                    {
                        var key = KeyInterop.KeyFromVirtualKey((int)data.vkCode);
                        KeyCaptured?.Invoke(this, new KeyCapturedEventArgs
                        {
                            Time = DateTime.Now,
                            KeyName = key == Key.None ? $"VK_{data.vkCode}" : key.ToString(),
                            WindowTitle = NativeMethods.GetForegroundWindowTitle()
                        });
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }
    }
}
