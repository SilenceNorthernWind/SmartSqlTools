using System;
using System.Runtime.InteropServices;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 被控端输入注入：SendInput 绝对坐标鼠标 + 虚拟键。UAC 安全桌面下不会生效（系统隔离）。
    /// </summary>
    internal static class RemoteInputInjector
    {
        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;

        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
        private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;

        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        public static void MoveTo(int screenX, int screenY)
        {
            var bounds = Capture.ScreenCaptureService.GetVirtualScreenBounds();
            var width = Math.Max(1, bounds.Width - 1);
            var height = Math.Max(1, bounds.Height - 1);
            var input = new INPUT { type = INPUT_MOUSE };
            input.u.mi.dx = (int)Math.Round((screenX - bounds.Left) * 65535.0 / width);
            input.u.mi.dy = (int)Math.Round((screenY - bounds.Top) * 65535.0 / height);
            input.u.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
            Send(input);
        }

        public static void Button(int button, bool down)
        {
            uint flag;
            if (button == 2)
            {
                flag = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP;
            }
            else if (button == 3)
            {
                flag = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
            }
            else
            {
                flag = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
            }
            var input = new INPUT { type = INPUT_MOUSE };
            input.u.mi.dwFlags = flag;
            Send(input);
        }

        public static void Wheel(int delta)
        {
            var input = new INPUT { type = INPUT_MOUSE };
            input.u.mi.mouseData = unchecked((uint)delta);
            input.u.mi.dwFlags = MOUSEEVENTF_WHEEL;
            Send(input);
        }

        public static void Key(int virtualKey, bool down)
        {
            var input = new INPUT { type = INPUT_KEYBOARD };
            input.u.ki.wVk = (ushort)virtualKey;
            input.u.ki.dwFlags = down ? 0u : KEYEVENTF_KEYUP;
            if (IsExtendedKey(virtualKey))
            {
                input.u.ki.dwFlags |= KEYEVENTF_EXTENDEDKEY;
            }
            Send(input);
        }

        private static void Send(INPUT input)
        {
            var array = new[] { input };
            SendInput(1, array, Marshal.SizeOf(typeof(INPUT)));
        }

        private static bool IsExtendedKey(int vk)
        {
            switch (vk)
            {
                case 0x21: // PageUp
                case 0x22: // PageDown
                case 0x23: // End
                case 0x24: // Home
                case 0x25: // Left
                case 0x26: // Up
                case 0x27: // Right
                case 0x28: // Down
                case 0x2D: // Insert
                case 0x2E: // Delete
                case 0x5B: // LWin
                case 0x5C: // RWin
                case 0x5D: // Apps
                case 0x6F: // Divide
                case 0x90: // NumLock
                case 0xA3: // RightControl
                case 0xA5: // RightAlt
                    return true;
                default:
                    return false;
            }
        }
    }
}
