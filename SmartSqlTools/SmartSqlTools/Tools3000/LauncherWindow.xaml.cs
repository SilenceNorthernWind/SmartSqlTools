using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using SmartSqlTools.Framework;
using SmartSqlTools.Framework.SqliteModel;
using SmartSqlTools.Helper;

namespace SmartSqlTools.Tools3000
{
    public sealed class LauncherItem
    {
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string Path { get; set; }
        public string Kind { get; set; }
        public string ActionKey { get; set; }
    }

    /// <summary>
    /// GeekDesk 风格的快速启动器：搜索本地索引、打开路径/网址、执行快捷动作。
    /// </summary>
    public partial class LauncherWindow : Window
    {
        private readonly SQLiteHelper _helper;
        private readonly Action<string> _actionHandler;
        private readonly List<ToolsIndexItem> _allItems = new List<ToolsIndexItem>();
        private readonly List<LauncherItem> _actions = new List<LauncherItem>();
        private readonly DispatcherTimer _debounce;

        public LauncherWindow(SQLiteHelper helper, Action<string> actionHandler)
        {
            InitializeComponent();
            _helper = helper;
            _actionHandler = actionHandler;
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _debounce.Tick += Debounce_Tick;
            Loaded += LauncherWindow_Loaded;
            PreviewKeyDown += LauncherWindow_PreviewKeyDown;
            Deactivated += LauncherWindow_Deactivated;
        }

        private void LauncherWindow_Loaded(object sender, RoutedEventArgs e)
        {
            BuildActions();
            try
            {
                _allItems.AddRange(_helper.db.Query<ToolsIndexItem>(
                    "SELECT * FROM ToolsIndexItem WHERE Kind = ? ORDER BY ModifiedTime DESC LIMIT 20000", "File"));
            }
            catch
            {
                // 索引为空或不可读时仍可执行快捷动作
            }
            Fill(string.Empty);
            SearchBox.Focus();
            Activate();
        }

        private void BuildActions()
        {
            _actions.Clear();
            _actions.Add(new LauncherItem { Title = "区域截图 / GIF 录制", Subtitle = "拖动选择区域，支持贴图与马赛克", Kind = "动作", ActionKey = "capture" });
            _actions.Add(new LauncherItem { Title = "剪贴板历史", Subtitle = "查看、复制、导出剪贴板记录", Kind = "动作", ActionKey = "clipboard" });
            _actions.Add(new LauncherItem { Title = "文件索引", Subtitle = "MFT / 目录扫描与正文搜索", Kind = "动作", ActionKey = "files" });
            _actions.Add(new LauncherItem { Title = "截图索引", Subtitle = "扫描并管理截图目录", Kind = "动作", ActionKey = "shot" });
            _actions.Add(new LauncherItem { Title = "局域网互传", Subtitle = "手机浏览器扫码上传/下载", Kind = "动作", ActionKey = "transfer" });
            _actions.Add(new LauncherItem { Title = "鼠标手势设置", Subtitle = "方向序列映射到动作或脚本", Kind = "动作", ActionKey = "gesture" });
            _actions.Add(new LauncherItem { Title = "打开设置", Subtitle = "模块开关、热键与目录配置", Kind = "动作", ActionKey = "settings" });
        }

        private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _debounce.Stop();
            _debounce.Start();
        }

        private void Debounce_Tick(object sender, EventArgs e)
        {
            _debounce.Stop();
            Fill(SearchBox.Text);
        }

        private void Fill(string keyword)
        {
            keyword = (keyword ?? string.Empty).Trim();
            var results = new List<LauncherItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (keyword.Length == 0)
            {
                results.AddRange(_actions);
                foreach (var item in _allItems.Take(18))
                {
                    if (!File.Exists(item.FullPath))
                    {
                        continue;
                    }
                    results.Add(ToLauncherItem(item));
                }
            }
            else
            {
                if (keyword.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    keyword.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new LauncherItem { Title = "打开网址", Subtitle = keyword, Path = keyword, Kind = "网址" });
                }

                if (File.Exists(keyword))
                {
                    results.Add(new LauncherItem { Title = "打开文件：" + Path.GetFileName(keyword), Subtitle = keyword, Path = keyword, Kind = "路径" });
                }
                else if (Directory.Exists(keyword))
                {
                    results.Add(new LauncherItem { Title = "打开文件夹：" + Path.GetFileName(keyword.TrimEnd('\\')), Subtitle = keyword, Path = keyword, Kind = "路径" });
                }

                foreach (var action in _actions.Where(x =>
                    Contains(x.Title, keyword) || Contains(x.Subtitle, keyword)))
                {
                    results.Add(action);
                }

                foreach (var item in _allItems.Where(x =>
                    Contains(x.FileName, keyword) || Contains(x.FullPath, keyword)).Take(40))
                {
                    if (seen.Add(item.FullPath))
                    {
                        results.Add(ToLauncherItem(item));
                    }
                }

                if (keyword.Length >= 3)
                {
                    foreach (var hit in ToolsContentIndexer.Search(_helper, keyword, 10))
                    {
                        if (!seen.Add(hit.FullPath))
                        {
                            continue;
                        }
                        var snippet = (hit.Snippet ?? string.Empty).Replace("[", string.Empty).Replace("]", string.Empty);
                        results.Add(new LauncherItem
                        {
                            Title = hit.FileName,
                            Subtitle = "正文命中：" + snippet,
                            Path = hit.FullPath,
                            Kind = "正文"
                        });
                    }
                }
            }

            ResultList.ItemsSource = results;
            if (results.Count > 0)
            {
                ResultList.SelectedIndex = 0;
            }
        }

        private static LauncherItem ToLauncherItem(ToolsIndexItem item)
        {
            return new LauncherItem
            {
                Title = item.FileName,
                Subtitle = item.FullPath,
                Path = item.FullPath,
                Kind = "文件"
            };
        }

        private void LauncherWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                OpenSelected((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control);
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                MoveSelection(1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                MoveSelection(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Space)
            {
                // 仅当焦点在结果列表时用空格预览，避免影响搜索词中的空格
                if (ResultList.IsKeyboardFocusWithin && ResultList.SelectedItem is LauncherItem item &&
                    !string.IsNullOrEmpty(item.Path) && File.Exists(item.Path))
                {
                    FilePreviewWindow.ShowPreview(null, item.Path);
                    e.Handled = true;
                }
            }
        }

        private void MoveSelection(int delta)
        {
            if (ResultList.Items.Count == 0)
            {
                return;
            }
            var index = ResultList.SelectedIndex + delta;
            if (index < 0) index = 0;
            if (index >= ResultList.Items.Count) index = ResultList.Items.Count - 1;
            ResultList.SelectedIndex = index;
            ResultList.ScrollIntoView(ResultList.SelectedItem);
        }

        private void OpenSelected(bool reveal)
        {
            if (!(ResultList.SelectedItem is LauncherItem item))
            {
                return;
            }
            if (!string.IsNullOrEmpty(item.ActionKey))
            {
                // 先关闭启动器，避免它挡住截图选择层或其它动作窗口
                var actionKey = item.ActionKey;
                Close();
                _actionHandler?.Invoke(actionKey);
                return;
            }
            if (string.IsNullOrWhiteSpace(item.Path))
            {
                return;
            }

            try
            {
                if (reveal && File.Exists(item.Path))
                {
                    Process.Start("explorer.exe", $"/select,\"{item.Path}\"");
                }
                else if (Directory.Exists(item.Path))
                {
                    Process.Start("explorer.exe", $"\"{item.Path}\"");
                }
                else
                {
                    Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
                }
                Close();
            }
            catch (Exception ex)
            {
                Oops.God("打开失败：" + ex.Message);
            }
        }

        private void ResultList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            OpenSelected(false);
        }

        private void LauncherWindow_Deactivated(object sender, EventArgs e)
        {
            Close();
        }

        private static bool Contains(string source, string keyword)
        {
            return !string.IsNullOrEmpty(source) &&
                   source.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
