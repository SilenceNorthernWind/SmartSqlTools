using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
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
        // 多个窗口/管理器共用同一窗口句柄时，热键 ID 必须全局唯一。
        private static int _nextId = 0x4A00;
        private readonly Dictionary<int, string> _idToModule = new Dictionary<int, string>();
        private readonly Dictionary<int, string> _idToGesture = new Dictionary<int, string>();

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

            var normalized = NormalizeGesture(modifiers, vk);
            foreach (var pair in _idToGesture)
            {
                if (pair.Value == normalized)
                {
                    error = "该热键已在本程序中注册";
                    return false;
                }
            }

            var id = System.Threading.Interlocked.Increment(ref _nextId);
            if (!NativeMethods.RegisterHotKey(_hwnd, id, modifiers | NativeMethods.MOD_NOREPEAT, vk))
            {
                var code = Marshal.GetLastWin32Error();
                var text = code == 1409 ? "已被其他程序占用" : new Win32Exception(code).Message;
                error = $"注册失败：{text}（错误码 {code}）";
                return false;
            }
            _idToModule[id] = moduleName;
            _idToGesture[id] = normalized;
            return true;
        }

        /// <summary>
        /// 按模块名注销，用于设置页修改热键后立即释放旧组合。
        /// </summary>
        public void Unregister(string moduleName)
        {
            foreach (var pair in _idToModule.Where(x => string.Equals(x.Value, moduleName, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                if (_hwnd != IntPtr.Zero)
                {
                    NativeMethods.UnregisterHotKey(_hwnd, pair.Key);
                }
                _idToModule.Remove(pair.Key);
                _idToGesture.Remove(pair.Key);
            }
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
            _idToGesture.Clear();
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

        private static string NormalizeGesture(uint modifiers, uint virtualKey)
        {
            return modifiers.ToString("X") + ":" + virtualKey.ToString("X");
        }

        /// <summary>
        /// 供设置页校验：只要格式正确就返回规范化文本。
        /// </summary>
        public static bool TryNormalizeGesture(string gesture, out string normalized, out string error)
        {
            normalized = string.Empty;
            if (!TryParseGesture(gesture, out var modifiers, out var virtualKey, out error))
            {
                return false;
            }
            normalized = NormalizeGesture(modifiers, virtualKey);
            return true;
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
