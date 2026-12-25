using System;
using System.Drawing;
using System.Windows.Forms;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 托盘图标：参考 Flow Launcher 的 NotifyIcon + 右键菜单。
    /// 左键切换主窗口，右键提供启动器、截图、剪贴板、设置和退出。
    /// </summary>
    public sealed class TrayIconService : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly Action _toggleMain;
        private bool _disposed;

        public TrayIconService(Action toggleMain, Action openLauncher, Action capture,
            Action clipboard, Action settings, Action exit)
        {
            _toggleMain = toggleMain;

            var menu = new ContextMenuStrip();
            menu.Items.Add(CreateItem("打开主界面", toggleMain));
            menu.Items.Add(CreateItem("快速启动器  Ctrl+Alt+Space", openLauncher));
            menu.Items.Add(CreateItem("区域截图 / GIF  Ctrl+Alt+A", capture));
            menu.Items.Add(CreateItem("剪贴板历史", clipboard));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(CreateItem("设置", settings));
            menu.Items.Add(CreateItem("退出 SmartSqlTools", exit));

            Icon icon = null;
            try
            {
                var path = StartupManager.ExecutablePath;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    icon = Icon.ExtractAssociatedIcon(path);
                }
            }
            catch
            {
            }

            _notifyIcon = new NotifyIcon
            {
                Icon = icon ?? SystemIcons.Application,
                Text = "SmartSqlTools",
                ContextMenuStrip = menu,
                Visible = true
            };
            _notifyIcon.MouseClick += NotifyIcon_MouseClick;
        }

        private static ToolStripMenuItem CreateItem(string text, Action action)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += (s, e) => action?.Invoke();
            return item;
        }

        private void NotifyIcon_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _toggleMain?.Invoke();
            }
        }

        public bool Visible
        {
            get { return !_disposed && _notifyIcon.Visible; }
            set
            {
                if (_disposed)
                {
                    return;
                }
                _notifyIcon.Visible = value;
            }
        }

        public void ShowBalloon(string title, string text)
        {
            if (_disposed || !_notifyIcon.Visible)
            {
                return;
            }
            try
            {
                _notifyIcon.ShowBalloonTip(2500, title, text, ToolTipIcon.Info);
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            try
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
            catch
            {
            }
        }
    }
}
