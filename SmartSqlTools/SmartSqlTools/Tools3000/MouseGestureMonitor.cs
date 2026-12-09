using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// WH_MOUSE_LL 鼠标手势：按住右键拖拽，按方向序列匹配。
    /// </summary>
    public sealed class MouseGestureMonitor : IDisposable
    {
        private readonly NativeMethods.LowLevelMouseProc _proc;
        private IntPtr _hook = IntPtr.Zero;
        private bool _active;
        private readonly List<NativeMethods.POINT> _points = new List<NativeMethods.POINT>();

        public event EventHandler<string> GestureDetected;

        public MouseGestureMonitor()
        {
            _proc = HookCallback;
        }

        public bool IsRunning => _hook != IntPtr.Zero;

        public bool Start(out string error)
        {
            if (_hook != IntPtr.Zero)
            {
                error = null;
                return true;
            }
            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL, _proc, NativeMethods.GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
            {
                error = "鼠标钩子安装失败，错误码 " + Marshal.GetLastWin32Error();
                return false;
            }
            error = null;
            return true;
        }

        public void Stop()
        {
            if (_hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            _active = false;
            _points.Clear();
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var message = wParam.ToInt32();
                if (message == NativeMethods.WM_RBUTTONDOWN)
                {
                    var info = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                    _active = true;
                    _points.Clear();
                    _points.Add(info.pt);
                }
                else if (message == NativeMethods.WM_MOUSEMOVE && _active)
                {
                    var info = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                    var last = _points[_points.Count - 1];
                    var dx = info.pt.X - last.X;
                    var dy = info.pt.Y - last.Y;
                    if (dx * dx + dy * dy >= 36)
                    {
                        _points.Add(info.pt);
                    }
                }
                else if (message == NativeMethods.WM_RBUTTONUP && _active)
                {
                    _active = false;
                    var pattern = BuildPattern();
                    if (!string.IsNullOrEmpty(pattern))
                    {
                        GestureDetected?.Invoke(this, pattern);
                        return (IntPtr)1; // 阻止右键菜单
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        /// <summary>
        /// 把轨迹压缩成 U/D/L/R 序列。
        /// </summary>
        private string BuildPattern()
        {
            if (_points.Count < 2)
            {
                return string.Empty;
            }
            var builder = new StringBuilder();
            var segmentX = 0;
            var segmentY = 0;
            char lastDirection = '\0';

            for (var i = 1; i < _points.Count; i++)
            {
                segmentX += _points[i].X - _points[i - 1].X;
                segmentY += _points[i].Y - _points[i - 1].Y;

                if (Math.Abs(segmentX) < 24 && Math.Abs(segmentY) < 24)
                {
                    continue;
                }

                char direction;
                if (Math.Abs(segmentX) >= Math.Abs(segmentY))
                {
                    direction = segmentX > 0 ? 'R' : 'L';
                }
                else
                {
                    direction = segmentY > 0 ? 'D' : 'U';
                }

                if (direction != lastDirection)
                {
                    builder.Append(direction);
                    lastDirection = direction;
                    if (builder.Length >= 8)
                    {
                        break;
                    }
                }
                segmentX = 0;
                segmentY = 0;
            }
            return builder.ToString();
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
