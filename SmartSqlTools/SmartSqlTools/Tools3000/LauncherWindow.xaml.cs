using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using SmartSqlTools.Framework;
using SmartSqlTools.Tools3000.Search;
using SmartSqlTools.Framework.SqliteModel;
using SmartSqlTools.Helper;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// WinShun 风格的快速启动器：文件、应用、系统设置、动作统一搜索，
    /// 支持拼音首字母、查询语法、类型筛选和明暗主题。
    /// </summary>
    public partial class LauncherWindow : Window
    {
        private readonly SQLiteHelper _helper;
        private readonly Action<string> _actionHandler;
        private readonly DispatcherTimer _debounce;
        private readonly List<ToggleButton> _scopeButtons = new List<ToggleButton>();
        private readonly List<ToggleButton> _sortButtons = new List<ToggleButton>();
        private readonly List<ToggleButton> _typeButtons = new List<ToggleButton>();
        private LauncherSearchEngine _engine;
        private Tools3000Config _config;
        private LauncherScope _scope = LauncherScope.All;
        private LauncherTypeFilter _typeFilter = LauncherTypeFilter.All;
        private LauncherSort _sort = LauncherSort.Relevance;
        private bool _built;
        private bool _closing;
        private string _initialQuery;

        /// <summary>
        /// 使用跨窗口共享的文件索引缓存；探针/测试可设为 false 以注入自定义数据。
        /// </summary>
        public bool UseSharedIndex { get; set; } = true;

        public LauncherWindow(SQLiteHelper helper, Action<string> actionHandler, string initialQuery = null)
        {
            InitializeComponent();
            _helper = helper;
            _actionHandler = actionHandler;
            _config = Tools3000ConfigService.Load();
            _initialQuery = initialQuery;

            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            _debounce.Tick += Debounce_Tick;

            _scopeButtons.AddRange(new[] { ScopeAll, ScopeFiles, ScopeContent, ScopeApps, ScopeSettings, ScopeActions });
            _sortButtons.AddRange(new[] { SortRelevance, SortNewest, SortOldest });
            foreach (var button in _scopeButtons)
            {
                button.Click += Scope_Click;
            }
            foreach (var button in _sortButtons)
            {
                button.Click += Sort_Click;
            }

            BuildTypeChips();
            LauncherThemeHelper.Apply(this, LauncherThemeHelper.ResolveIsDark(_config.LauncherTheme));
            ThemeWatcher.EnsureStarted();
            ThemeWatcher.Changed += ThemeWatcher_Changed;
            PreviewKeyDown += LauncherWindow_PreviewKeyDown;
            Deactivated += LauncherWindow_Deactivated;
            Closing += (s, e) =>
            {
                _closing = true;
                ThemeWatcher.Changed -= ThemeWatcher_Changed;
            };
            Loaded += LauncherWindow_Loaded;
            SourceInitialized += (s, e) => LauncherWindowVisuals.TryEnableRoundedCorners(this);
        }

        private void LauncherWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (_built)
            {
                SearchBox.Focus();
                return;
            }
            _built = true;

            PositionWindow();
            var actions = BuildActions();
            _engine = new LauncherSearchEngine(_helper, actions, _config.ContentIndexEnabled);
            if (UseSharedIndex)
            {
                var cached = LauncherFileCache.Snapshot();
                if (cached != null)
                {
                    _engine.LoadLauncherItems(cached);
                }
                else
                {
                    // Everything 式后台缓存：先出界面，索引加载完再刷新结果。
                    EmptyHint.Text = "正在加载文件索引…";
                    EmptyHint.Visibility = Visibility.Visible;
                    var dispatcher = Dispatcher;
                    LauncherFileCache.EnsureAsync(_helper.connstr, items => dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_closing)
                        {
                            return;
                        }
                        _engine?.LoadLauncherItems(items);
                        Fill(SearchBox.Text);
                    })));
                }
            }
            else
            {
                try
                {
                    var items = _helper.db.Query<ToolsIndexItem>(
                        "SELECT * FROM ToolsIndexItem WHERE Kind = ? ORDER BY ModifiedTime DESC LIMIT 20000", "File");
                    _engine.LoadFiles(items);
                }
                catch
                {
                    // 索引为空或不可读时仍可执行快捷动作
                }
            }

            if (!string.IsNullOrWhiteSpace(_initialQuery))
            {
                SearchBox.Text = _initialQuery.Trim();
                SearchBox.CaretIndex = SearchBox.Text.Length;
            }
            Fill(SearchBox.Text);
            SearchBox.Focus();
            Activate();
            PlayShowAnimation();

            // 开始菜单扫描放后台，避免首次打开卡顿
            Task.Run(() => StartMenuAppScanner.Scan()).ContinueWith(task =>
            {
                if (task.IsFaulted || task.Result == null)
                {
                    return;
                }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _engine?.SetApps(task.Result);
                    if (string.IsNullOrWhiteSpace(SearchBox.Text) || _scope == LauncherScope.Apps)
                    {
                        Fill(SearchBox.Text);
                    }
                }));
            });
        }

        /// <summary>
        /// 设置窗口打开时切换外观（System / Light / Dark）。
        /// </summary>
        public void ApplyTheme(string setting)
        {
            _config.LauncherTheme = string.IsNullOrWhiteSpace(setting) ? LauncherThemeHelper.System : setting;
            LauncherThemeHelper.Apply(this, LauncherThemeHelper.ResolveIsDark(_config.LauncherTheme));
        }

        /// <summary>
        /// 右键菜单 / 第二实例再次打开时更新预填查询。
        /// </summary>
        public void ApplyInitialQuery(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return;
            }
            _initialQuery = query;
            SearchBox.Text = query.Trim();
            SearchBox.CaretIndex = SearchBox.Text.Length;
            if (_built)
            {
                Fill(SearchBox.Text);
            }
            SearchBox.Focus();
        }

        private void ThemeWatcher_Changed(object sender, bool dark)
        {
            if (_closing || !string.Equals(_config.LauncherTheme, LauncherThemeHelper.System, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            LauncherThemeHelper.Apply(this, dark);
        }

        private void PositionWindow()        {
            var area = SystemParameters.WorkArea;
            Left = area.Left + Math.Max(0, (area.Width - ActualWidth) / 2);
            Top = area.Top + Math.Max(24, (area.Height - ActualHeight) * 0.28);
        }

        private void PlayShowAnimation()
        {
            RootGrid.Opacity = 0;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            var slide = new DoubleAnimation(-6, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            RootGrid.BeginAnimation(OpacityProperty, fade);
            RootTranslate.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        private List<LauncherItem> BuildActions()
        {
            return new List<LauncherItem>
            {
                new LauncherItem { Title = "区域截图 / GIF 录制", Subtitle = "拖动选择区域，支持贴图与马赛克", Kind = "动作", ActionKey = "capture", Type = LauncherTypeFilter.Other },
                new LauncherItem { Title = "剪贴板历史", Subtitle = "查看、复制、导出剪贴板记录", Kind = "动作", ActionKey = "clipboard", Type = LauncherTypeFilter.Other },
                new LauncherItem { Title = "文件索引", Subtitle = "MFT / 目录扫描与正文搜索", Kind = "动作", ActionKey = "files", Type = LauncherTypeFilter.Other },
                new LauncherItem { Title = "截图索引", Subtitle = "扫描并管理截图目录", Kind = "动作", ActionKey = "shot", Type = LauncherTypeFilter.Other },
                new LauncherItem { Title = "局域网互传", Subtitle = "手机浏览器扫码上传/下载", Kind = "动作", ActionKey = "transfer", Type = LauncherTypeFilter.Other },
                new LauncherItem { Title = "鼠标手势设置", Subtitle = "方向序列映射到动作或脚本", Kind = "动作", ActionKey = "gesture", Type = LauncherTypeFilter.Other },
                new LauncherItem { Title = "打开设置", Subtitle = "模块开关、热键与目录配置", Kind = "动作", ActionKey = "settings", Type = LauncherTypeFilter.Other }
            };
        }

        private void BuildTypeChips()
        {
            var types = new[]
            {
                LauncherTypeFilter.All,
                LauncherTypeFilter.Folder,
                LauncherTypeFilter.Document,
                LauncherTypeFilter.Image,
                LauncherTypeFilter.Video,
                LauncherTypeFilter.Audio,
                LauncherTypeFilter.Archive,
                LauncherTypeFilter.Program,
                LauncherTypeFilter.Code,
                LauncherTypeFilter.Other
            };
            foreach (var type in types)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                if (type != LauncherTypeFilter.All)
                {
                    content.Children.Add(new Ellipse
                    {
                        Width = 7,
                        Height = 7,
                        Margin = new Thickness(0, 0, 5, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Fill = LauncherPalette.TypeBrush(type)
                    });
                }
                content.Children.Add(new TextBlock
                {
                    Text = LauncherFileTypes.DisplayName(type),
                    FontSize = 11
                });

                var button = new ToggleButton
                {
                    Content = content,
                    Tag = type,
                    Style = (Style)FindResource("TypeChipStyle"),
                    IsChecked = type == LauncherTypeFilter.All
                };
                button.Click += TypeChip_Click;
                _typeButtons.Add(button);
                TypeChips.Children.Add(button);
            }
        }

        private void Scope_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is ToggleButton button) || !(button.Tag is string tag) ||
                !Enum.TryParse(tag, out LauncherScope scope))
            {
                return;
            }
            _scope = scope;
            EnsureSingleCheck(_scopeButtons, button);
            Fill(SearchBox.Text);
            SearchBox.Focus();
        }

        private void Sort_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is ToggleButton button) || !(button.Tag is string tag) ||
                !Enum.TryParse(tag, out LauncherSort sort))
            {
                return;
            }
            _sort = sort;
            EnsureSingleCheck(_sortButtons, button);
            Fill(SearchBox.Text);
        }

        private void TypeChip_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is ToggleButton button) || !(button.Tag is LauncherTypeFilter type))
            {
                return;
            }
            _typeFilter = type;
            EnsureSingleCheck(_typeButtons, button);
            Fill(SearchBox.Text);
            SearchBox.Focus();
        }

        private static void EnsureSingleCheck(List<ToggleButton> buttons, ToggleButton selected)
        {
            foreach (var button in buttons)
            {
                button.IsChecked = ReferenceEquals(button, selected);
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (Placeholder != null)
            {
                Placeholder.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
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
            if (_engine == null)
            {
                return;
            }
            keyword = keyword ?? string.Empty;
            var results = _engine.Search(keyword, _scope, _typeFilter, _sort, 300);
            var highlight = GetHighlightTerm(keyword);
            foreach (var item in results)
            {
                item.Highlight = item.GetHighlightText(highlight);
            }

            ResultList.ItemsSource = results;
            CountText.Text = (results.Count == 0 ? string.Empty : results.Count + " 项") + BuildIndexStatus();
            if (results.Count == 0)
            {
                EmptyHint.Text = UseSharedIndex && LauncherFileCache.IsLoading
                    ? "正在加载文件索引…"
                    : "没有找到结果。试试 ext:pdf、size:>10mb、dm:7d，或用 | 分隔多个关键词。";
            }
            EmptyHint.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (results.Count > 0)
            {
                ResultList.SelectedIndex = 0;
                ResultList.ScrollIntoView(ResultList.SelectedItem);
            }
        }

        private static string GetHighlightTerm(string keyword)
        {
            var parsed = ParsedQuery.Parse(keyword);
            var token = parsed.TextTokens.FirstOrDefault(x => x.Text.Length > 0);
            return token?.Text ?? string.Empty;
        }

        private void LauncherWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    CloseLauncher();
                    e.Handled = true;
                    return;
                case Key.Enter:
                    OpenSelected((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control);
                    e.Handled = true;
                    return;
                case Key.Down:
                    MoveSelection(1);
                    e.Handled = true;
                    return;
                case Key.Up:
                    MoveSelection(-1);
                    e.Handled = true;
                    return;
                case Key.PageDown:
                    MoveSelection(8);
                    e.Handled = true;
                    return;
                case Key.PageUp:
                    MoveSelection(-8);
                    e.Handled = true;
                    return;
                case Key.Tab:
                    CycleScope((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? -1 : 1);
                    e.Handled = true;
                    return;
                case Key.Space:
                    if (ResultList.IsKeyboardFocusWithin && PreviewSelected())
                    {
                        e.Handled = true;
                    }
                    return;
                case Key.C:
                    if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
                        ResultList.IsKeyboardFocusWithin && ResultList.SelectedItem is LauncherItem copyItem &&
                        !string.IsNullOrEmpty(copyItem.Path))
                    {
                        try
                        {
                            Clipboard.SetText(copyItem.Path);
                        }
                        catch
                        {
                        }
                        e.Handled = true;
                    }
                    return;
                case Key.S:
                    if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                    {
                        var current = 0;
                        for (var i = 0; i < _sortButtons.Count; i++)
                        {
                            if (_sortButtons[i].IsChecked == true)
                            {
                                current = i;
                                break;
                            }
                        }
                        var next = (current + 1) % _sortButtons.Count;
                        _sortButtons[next].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        e.Handled = true;
                    }
                    return;
                case Key.P:
                    if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
                    {
                        PreviewSelected();
                        e.Handled = true;
                    }
                    return;
            }

            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
                e.Key >= Key.D1 && e.Key <= Key.D9)
            {
                var index = e.Key - Key.D1;
                if (index < ResultList.Items.Count)
                {
                    ResultList.SelectedIndex = index;
                    OpenSelected(false);
                    e.Handled = true;
                }
            }
        }

        private void CycleScope(int delta)
        {
            var current = _scopeButtons.FindIndex(x => x.IsChecked == true);
            if (current < 0)
            {
                current = 0;
            }
            var next = (current + delta) % _scopeButtons.Count;
            if (next < 0)
            {
                next += _scopeButtons.Count;
            }
            _scopeButtons[next].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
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

        private bool PreviewSelected()
        {
            if (ResultList.SelectedItem is LauncherItem item &&
                !string.IsNullOrEmpty(item.Path) && File.Exists(item.Path))
            {
                FilePreviewWindow.ShowPreview(null, item.Path);
                return true;
            }
            return false;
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
                CloseLauncher();
                _actionHandler?.Invoke(actionKey);
                return;
            }
            if (string.IsNullOrWhiteSpace(item.Path))
            {
                return;
            }

            try
            {
                if (item.Path.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
                }
                else if (item.Path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         item.Path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
                }
                else if (reveal && File.Exists(item.Path))
                {
                    Process.Start("explorer.exe", $"/select,\"{item.Path}\"");
                }
                else if (reveal && Directory.Exists(item.Path))
                {
                    Process.Start("explorer.exe", $"/select,\"{item.Path.TrimEnd('\\')}\"");
                }
                else if (Directory.Exists(item.Path))
                {
                    Process.Start("explorer.exe", $"\"{item.Path}\"");
                }
                else if (File.Exists(item.Path))
                {
                    Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
                }
                else
                {
                    Oops.God("文件不存在：" + item.Path);
                    return;
                }
                CloseLauncher();
            }
            catch (Exception ex)
            {
                Oops.God("打开失败：" + ex.Message);
            }
        }

        private string BuildIndexStatus()
        {
            if (!UseSharedIndex)
            {
                return string.Empty;
            }
            if (LauncherFileCache.IsLoading)
            {
                return " · 索引加载中";
            }
            if (!LauncherFileCache.IsLoaded)
            {
                return " · 索引未加载";
            }
            var count = LauncherFileCache.Count;
            return count > 0 ? $" · 索引 {count:N0} 条" : " · 尚未建立索引";
        }

        private void ResultList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(ResultList, e.OriginalSource as DependencyObject) is ListBoxItem container)
            {
                container.IsSelected = true;
                container.Focus();
            }
        }

        private void ResultMenu_Opened(object sender, RoutedEventArgs e)
        {
            var item = ResultList.SelectedItem as LauncherItem;
            var hasPath = item != null && !string.IsNullOrWhiteSpace(item.Path);
            var localPath = hasPath &&
                            !item.Path.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) &&
                            !item.Path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                            !item.Path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            MenuOpen.IsEnabled = item != null;
            MenuReveal.IsEnabled = localPath;
            MenuCopyPath.IsEnabled = hasPath;
            MenuCopyName.IsEnabled = item != null;
            MenuProperties.IsEnabled = localPath && (File.Exists(item.Path) || Directory.Exists(item.Path));
        }

        private void ResultMenuOpen_Click(object sender, RoutedEventArgs e)
        {
            OpenSelected(false);
        }

        private void ResultMenuReveal_Click(object sender, RoutedEventArgs e)
        {
            OpenSelected(true);
        }

        private void ResultMenuCopyPath_Click(object sender, RoutedEventArgs e)
        {
            if (ResultList.SelectedItem is LauncherItem item && !string.IsNullOrWhiteSpace(item.Path))
            {
                TrySetClipboard(item.Path);
            }
        }

        private void ResultMenuCopyName_Click(object sender, RoutedEventArgs e)
        {
            if (ResultList.SelectedItem is LauncherItem item && !string.IsNullOrWhiteSpace(item.Title))
            {
                TrySetClipboard(item.Title);
            }
        }

        private void ResultMenuProperties_Click(object sender, RoutedEventArgs e)
        {
            if (ResultList.SelectedItem is LauncherItem item && !string.IsNullOrWhiteSpace(item.Path) &&
                (File.Exists(item.Path) || Directory.Exists(item.Path)))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/properties,\"" + item.Path + "\"")
                    {
                        UseShellExecute = true
                    });
                    CloseLauncher();
                }
                catch (Exception ex)
                {
                    Oops.God("无法打开属性：" + ex.Message);
                }
            }
        }

        private static void TrySetClipboard(string text)
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch
            {
            }
        }

        private void ResultList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            OpenSelected(false);
        }

        private void CloseLauncher()
        {
            if (_closing)
            {
                return;
            }
            _closing = true;
            Close();
        }

        private void LauncherWindow_Deactivated(object sender, EventArgs e)
        {
            CloseLauncher();
        }
    }
}
