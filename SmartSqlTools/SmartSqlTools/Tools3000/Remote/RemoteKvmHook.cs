using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// Oink 式 KVM 直控：控制端用 WH_KEYBOARD_LL / WH_MOUSE_LL 截获本机键鼠，
    /// 键盘、鼠标按键与滚轮不再交给本机，而是直接转发到被控端；鼠标移动保留本机光标，
    /// 按本机虚拟桌面坐标映射到被控端虚拟桌面，因此可以自然覆盖被控端多显示器。
    /// Ctrl+Alt+Q / Ctrl+Alt+K 退出直控；鼠标碰到本机屏幕左右边缘时也可自动释放。
    /// </summary>
    public sealed class RemoteKvmHook : IDisposable
    {
        public delegate bool KvmPointMapper(int screenX, int screenY, out int hostX, out int hostY);

        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYUP = 0x0105;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const int LLKHF_INJECTED = 0x10;
        private const int LLMHF_INJECTED = 0x01;

        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;
        private const int VK_Q = 0x51;
        private const int VK_K = 0x4B;

        private readonly RemoteControlClient _client;
        private readonly object _keySync = new object();
        private readonly HashSet<int> _pressedKeys = new HashSet<int>();
        private readonly HashSet<int> _pressedButtons = new HashSet<int>();
        private NativeMethods.LowLevelKeyboardProc _keyboardProc;
        private NativeMethods.LowLevelMouseProc _mouseProc;
        private IntPtr _keyboardHook;
        private IntPtr _mouseHook;
        private volatile bool _active;
        private int _lastMoveTick;
        private int _edgeStartTick;
        private int _lastHostX;
        private int _lastHostY;
        private bool _ctrlDown;
        private bool _altDown;

        public RemoteKvmHook(RemoteControlClient client)
        {
            if (client == null)
            {
                throw new ArgumentNullException("client");
            }
            _client = client;
        }

        public KvmPointMapper Mapper { get; set; }

        /// <summary>鼠标碰到本机虚拟桌面左右边缘并停留约 300ms 时释放直控。</summary>
        public bool UseEdgeRelease { get; set; }

        public bool IsActive => _active;

        public event EventHandler ExitRequested;

        public event EventHandler EdgeReleaseRequested;

        public bool Start(out string error)
        {
            error = null;
            if (_active)
            {
                return true;
            }
            _pressedKeys.Clear();
            _pressedButtons.Clear();
            // 开启直控时如果 Ctrl/Alt 已经按住，键盘钩子收不到它们的按下事件，
            // 这里同步一次真实状态，保证 Ctrl+Alt+K/Q 仍然可用。
            _ctrlDown = IsAsyncKeyDown(VK_CONTROL) || IsAsyncKeyDown(VK_LCONTROL) || IsAsyncKeyDown(VK_RCONTROL);
            _altDown = IsAsyncKeyDown(VK_MENU) || IsAsyncKeyDown(VK_LMENU) || IsAsyncKeyDown(VK_RMENU);
            _edgeStartTick = 0;
            _keyboardProc = KeyboardProc;
            _mouseProc = MouseProc;
            var module = NativeMethods.GetModuleHandle(null);

            _keyboardHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_KEYBOARD_LL, _keyboardProc, module, 0);
            if (_keyboardHook == IntPtr.Zero)
            {
                error = "键盘钩子安装失败（错误码 " + Marshal.GetLastWin32Error() + "）";
                return false;
            }

            _mouseHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL, _mouseProc, module, 0);
            if (_mouseHook == IntPtr.Zero)
            {
                error = "鼠标钩子安装失败（错误码 " + Marshal.GetLastWin32Error() + "）";
                Uninstall();
                return false;
            }

            _active = true;
            return true;
        }

        public void Stop()
        {
            if (!_active && _keyboardHook == IntPtr.Zero && _mouseHook == IntPtr.Zero)
            {
                return;
            }
            _active = false;
            Uninstall();
            ReleaseAll();
        }

        private void Uninstall()
        {
            if (_keyboardHook != IntPtr.Zero)
            {
                try
                {
                    NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                }
                catch
                {
                }
                _keyboardHook = IntPtr.Zero;
            }
            if (_mouseHook != IntPtr.Zero)
            {
                try
                {
                    NativeMethods.UnhookWindowsHookEx(_mouseHook);
                }
                catch
                {
                }
                _mouseHook = IntPtr.Zero;
            }
            _keyboardProc = null;
            _mouseProc = null;
        }

        private void ReleaseAll()
        {
            int[] keys;
            lock (_keySync)
            {
                keys = new int[_pressedKeys.Count];
                _pressedKeys.CopyTo(keys);
                _pressedKeys.Clear();
            }
            foreach (var vk in keys)
            {
                try
                {
                    _client.SendKey(vk, false);
                }
                catch
                {
                }
            }

            int[] buttons;
            lock (_keySync)
            {
                buttons = new int[_pressedButtons.Count];
                _pressedButtons.CopyTo(buttons);
                _pressedButtons.Clear();
            }
            foreach (var button in buttons)
            {
                try
                {
                    _client.SendMouseButton(button, false, _lastHostX, _lastHostY);
                }
                catch
                {
                }
            }
        }

        private IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0 || !_active)
            {
                return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
            }
            try
            {
                var message = wParam.ToInt32();
                var down = message == NativeMethods.WM_KEYDOWN || message == NativeMethods.WM_SYSKEYDOWN;
                var up = message == WM_KEYUP || message == WM_SYSKEYUP;
                if (!down && !up)
                {
                    return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                }

                var info = (NativeMethods.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(
                    lParam, typeof(NativeMethods.KBDLLHOOKSTRUCT));
                if ((info.flags & LLKHF_INJECTED) != 0)
                {
                    return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                }

                var vk = (int)info.vkCode;
                UpdateModifiers(vk, down);
                if (down && (vk == VK_Q || vk == VK_K) && _ctrlDown && _altDown)
                {
                    RaiseExit();
                    return (IntPtr)1;
                }

                lock (_keySync)
                {
                    if (down)
                    {
                        _pressedKeys.Add(vk);
                    }
                    else
                    {
                        _pressedKeys.Remove(vk);
                    }
                }
                _client.SendKey(vk, down);
            }
            catch
            {
            }
            // 直控期间所有按键都不交给本机，避免本机快捷键/输入法抢焦点。
            return (IntPtr)1;
        }

        private void UpdateModifiers(int vk, bool down)
        {
            switch (vk)
            {
                case VK_CONTROL:
                case VK_LCONTROL:
                case VK_RCONTROL:
                    _ctrlDown = down;
                    break;
                case VK_MENU:
                case VK_LMENU:
                case VK_RMENU:
                    _altDown = down;
                    break;
            }
        }

        private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0 || !_active)
            {
                return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }
            try
            {
                var info = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                    lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                if ((info.flags & LLMHF_INJECTED) != 0)
                {
                    return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                var message = wParam.ToInt32();
                if (message == NativeMethods.WM_MOUSEMOVE)
                {
                    var now = Environment.TickCount;
                    if (unchecked(now - _lastMoveTick) >= 15)
                    {
                        _lastMoveTick = now;
                        int hostX;
                        int hostY;
                        if (TryMap(info.pt.X, info.pt.Y, out hostX, out hostY))
                        {
                            _lastHostX = hostX;
                            _lastHostY = hostY;
                            _client.SendMouseMove(hostX, hostY);
                        }
                        CheckEdge(info.pt.X, info.pt.Y);
                    }
                    // 鼠标移动不拦截，本机光标仍可移动，用绝对坐标映射到被控端。
                    return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                switch (message)
                {
                    case WM_LBUTTONDOWN:
                        SendButton(1, true, info.pt);
                        return (IntPtr)1;
                    case WM_LBUTTONUP:
                        SendButton(1, false, info.pt);
                        return (IntPtr)1;
                    case WM_RBUTTONDOWN:
                        SendButton(2, true, info.pt);
                        return (IntPtr)1;
                    case WM_RBUTTONUP:
                        SendButton(2, false, info.pt);
                        return (IntPtr)1;
                    case WM_MBUTTONDOWN:
                        SendButton(3, true, info.pt);
                        return (IntPtr)1;
                    case WM_MBUTTONUP:
                        SendButton(3, false, info.pt);
                        return (IntPtr)1;
                    case WM_MOUSEWHEEL:
                        var delta = (short)((info.mouseData >> 16) & 0xFFFF);
                        _client.SendWheel(delta);
                        return (IntPtr)1;
                    case WM_XBUTTONDOWN:
                    case WM_XBUTTONUP:
                        // SendInput 注入暂不支持侧键，直接吞掉，避免在本机误触。
                        return (IntPtr)1;
                }
            }
            catch
            {
            }
            return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private void SendButton(int button, bool down, NativeMethods.POINT point)
        {
            int hostX;
            int hostY;
            if (TryMap(point.X, point.Y, out hostX, out hostY))
            {
                _lastHostX = hostX;
                _lastHostY = hostY;
            }
            lock (_keySync)
            {
                if (down)
                {
                    _pressedButtons.Add(button);
                }
                else
                {
                    _pressedButtons.Remove(button);
                }
            }
            _client.SendMouseButton(button, down, _lastHostX, _lastHostY);
        }

        private bool TryMap(int screenX, int screenY, out int hostX, out int hostY)
        {
            hostX = 0;
            hostY = 0;
            var mapper = Mapper;
            if (mapper == null)
            {
                return false;
            }
            try
            {
                return mapper(screenX, screenY, out hostX, out hostY);
            }
            catch
            {
                return false;
            }
        }

        private void CheckEdge(int screenX, int screenY)
        {
            if (!UseEdgeRelease)
            {
                return;
            }
            var rect = GetVirtualScreenRect();
            var atEdge = screenX <= rect.Left + 1 || screenX >= rect.Right - 2;
            if (!atEdge)
            {
                _edgeStartTick = 0;
                return;
            }
            var now = Environment.TickCount;
            if (_edgeStartTick == 0)
            {
                _edgeStartTick = now;
                return;
            }
            if (unchecked(now - _edgeStartTick) >= 300)
            {
                _edgeStartTick = 0;
                var handler = EdgeReleaseRequested;
                if (handler != null)
                {
                    try
                    {
                        handler(this, EventArgs.Empty);
                    }
                    catch
                    {
                    }
                }
            }
        }

        private void RaiseExit()
        {
            var handler = ExitRequested;
            if (handler != null)
            {
                try
                {
                    handler(this, EventArgs.Empty);
                }
                catch
                {
                }
            }
        }

        internal static NativeMethods.RECT GetVirtualScreenRect()
        {
            const int SM_XVIRTUALSCREEN = 76;
            const int SM_YVIRTUALSCREEN = 77;
            const int SM_CXVIRTUALSCREEN = 78;
            const int SM_CYVIRTUALSCREEN = 79;
            var left = GetSystemMetrics(SM_XVIRTUALSCREEN);
            var top = GetSystemMetrics(SM_YVIRTUALSCREEN);
            var width = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            var height = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
            return new NativeMethods.RECT
            {
                Left = left,
                Top = top,
                Right = left + width,
                Bottom = top + height
            };
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private static bool IsAsyncKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
