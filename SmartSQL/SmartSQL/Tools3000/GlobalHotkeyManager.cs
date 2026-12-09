using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 全局热键管理：RegisterHotKey + HwndSource 消息钩子（WM_HOTKEY）
    /// </summary>
    public sealed class GlobalHotkeyManager : IDisposable
    {
        private IntPtr _hwnd;
        private HwndSource _source;
        private bool _attached;
        private Window _pendingWindow;
        private int _nextId = 0x4A00;
        private readonly Dictionary<int, string> _idToModule = new Dictionary<int, string>();

        /// <summary>
        /// 参数为模块名（ClipboardHistory / FileIndex / ScreenshotIndex）
        /// </summary>
        public event EventHandler<string> HotkeyPressed;

        public void Attach(Window window)
        {
            if (window == null || _attached || _pendingWindow != null)
            {
                return;
            }
            if (new WindowInteropHelper(window).Handle == IntPtr.Zero)
            {
                _pendingWindow = window;
                window.SourceInitialized += Window_SourceInitialized;
                return;
            }
            AttachCore(window);
        }

        private void Window_SourceInitialized(object sender, EventArgs e)
        {
            var window = _pendingWindow;
            if (window == null)
            {
                return;
            }
            _pendingWindow = null;
            window.SourceInitialized -= Window_SourceInitialized;
            Attach(window);
        }

        private void AttachCore(Window window)
        {
            _hwnd = new WindowInteropHelper(window).Handle;
            if (_hwnd == IntPtr.Zero)
            {
                return;
            }
            _source = HwndSource.FromHwnd(_hwnd);
            if (_source == null)
            {
                return;
            }
            _source.AddHook(WndProc);
            _attached = true;
        }

        /// <summary>
        /// 注册热键；失败返回 false 并给出原因（可能被其他程序占用）。
        /// </summary>
        public bool TryRegister(string moduleName, string gesture, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(gesture))
            {
                return false;
            }
            if (!_attached)
            {
                error = "窗口句柄未就绪";
                return false;
            }
            if (!TryParseGesture(gesture, out var modifiers, out var vk, out var parseError))
            {
                error = parseError;
                return false;
            }

            var id = _nextId++;
            if (!NativeMethods.RegisterHotKey(_hwnd, id, modifiers | NativeMethods.MOD_NOREPEAT, vk))
            {
                error = $"注册失败（可能已被其他程序占用），错误码 {Marshal.GetLastWin32Error()}";
                return false;
            }
            _idToModule[id] = moduleName;
            return true;
        }

        public void UnregisterAll()
        {
            if (_hwnd != IntPtr.Zero)
            {
                foreach (var id in _idToModule.Keys)
                {
                    NativeMethods.UnregisterHotKey(_hwnd, id);
                }
            }
            _idToModule.Clear();
        }

        public void Detach()
        {
            UnregisterAll();
            if (_source != null)
            {
                _source.RemoveHook(WndProc);
                _source = null;
            }
            _attached = false;
            _hwnd = IntPtr.Zero;
        }

        public void Dispose()
        {
            Detach();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_HOTKEY)
            {
                var id = wParam.ToInt32();
                if (_idToModule.TryGetValue(id, out var module))
                {
                    HotkeyPressed?.Invoke(this, module);
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        public static bool TryParseGesture(string gesture, out uint modifiers, out uint virtualKey, out string error)
        {
            modifiers = 0;
            virtualKey = 0;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(gesture))
            {
                error = "热键为空";
                return false;
            }

            var parts = gesture.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                error = "热键格式应类似 Ctrl+Alt+C";
                return false;
            }

            for (var i = 0; i < parts.Length - 1; i++)
            {
                switch (parts[i].Trim().ToLowerInvariant())
                {
                    case "ctrl":
                    case "control":
                        modifiers |= NativeMethods.MOD_CONTROL;
                        break;
                    case "alt":
                        modifiers |= NativeMethods.MOD_ALT;
                        break;
                    case "shift":
                        modifiers |= NativeMethods.MOD_SHIFT;
                        break;
                    case "win":
                    case "windows":
                        modifiers |= NativeMethods.MOD_WIN;
                        break;
                    default:
                        error = $"不支持的修饰键：{parts[i]}";
                        return false;
                }
            }

            var keyText = parts[parts.Length - 1].Trim();
            if (keyText.Length == 1 && char.IsDigit(keyText[0]))
            {
                virtualKey = (uint)keyText[0];
                return true;
            }
            if (Enum.TryParse<Key>(keyText, true, out var key) && key != Key.None)
            {
                virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
                return true;
            }
            if (keyText.Length == 1 && char.IsLetter(keyText[0]))
            {
                virtualKey = (uint)char.ToUpperInvariant(keyText[0]);
                return true;
            }

            error = $"不支持的按键：{keyText}";
            return false;
        }
    }
}
