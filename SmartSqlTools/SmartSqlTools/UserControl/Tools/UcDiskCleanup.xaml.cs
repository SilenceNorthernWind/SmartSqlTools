using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.WindowsAPICodePack.Dialogs;
using SmartSqlTools.Tools3000;
using SmartSqlTools.Tools3000.Cleanup;
using SmartSqlTools.Tools3000.Remote;

namespace SmartSqlTools.UserControl
{
    /// <summary>
    /// 磁盘清理 / 分析 / 查重 / 空间大户（BitBroom 移植版 UI）。
    /// 所有删除动作都先经过 CleanupPathGuard，并在界面上给出明确的二次确认。
    /// </summary>
    public partial class UcDiskCleanup : System.Windows.Controls.UserControl
    {
        private CleanupSettings _settings;
        private ObservableCollection<CategoryVm> _categories;
        private List<DuplicateGroupVm> _duplicateGroups;
        private DuplicateGroupVm _selectedDuplicateGroup;
        private CancellationTokenSource _cts;
        private bool _busy;

        public UcDiskCleanup()
        {
            InitializeComponent();
            Loaded += UcDiskCleanup_Loaded;
            Unloaded += UcDiskCleanup_Unloaded;
        }

        private void UcDiskCleanup_Loaded(object sender, RoutedEventArgs e)
        {
            if (_categories != null)
            {
                return;
            }
            _settings = CleanupSettingsService.Load();
            TextMinAge.Text = _settings.MinAgeHours.ToString();
            TextDupRoots.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            BuildAnalyzeRoots();
            ReloadCategories();
            TextCleanupStatus.Text = "就绪。配置：" + CleanupSettingsService.SettingsPath;
        }

        private void UcDiskCleanup_Unloaded(object sender, RoutedEventArgs e)
        {
            if (_cts != null)
            {
                _cts.Cancel();
            }
        }

        private void BuildAnalyzeRoots()
        {
            PanelAnalyzeRoots.Children.Clear();
            var systemRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                    {
                        continue;
                    }
                    var checkBox = new CheckBox
                    {
                        Content = drive.Name.TrimEnd('\\'),
                        Tag = drive.RootDirectory.FullName,
                        Margin = new Thickness(0, 0, 12, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        IsChecked = string.Equals(drive.Name, systemRoot, StringComparison.OrdinalIgnoreCase)
                    };
                    PanelAnalyzeRoots.Children.Add(checkBox);
                }
            }
            catch
            {
            }
            var profile = new CheckBox
            {
                Content = "用户目录",
                Tag = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            PanelAnalyzeRoots.Children.Add(profile);
        }

        private List<string> GetAnalyzeRoots()
        {
            var roots = new List<string>();
            foreach (var child in PanelAnalyzeRoots.Children.OfType<CheckBox>())
            {
                if (child.IsChecked == true && child.Tag != null)
                {
                    roots.Add(child.Tag.ToString());
                }
            }
            return roots;
        }

        private void ReloadCategories()
        {
            _categories = new ObservableCollection<CategoryVm>();
            var categories = CleanupSettingsService.BuildCategories(_settings);
            foreach (var category in categories)
            {
                var vm = new CategoryVm(category);
                foreach (var rule in category.Rules)
                {
                    var ruleVm = new RuleVm(rule, _settings.IsEnabled(rule), OnRuleToggled);
                    vm.Rules.Add(ruleVm);
                }
                vm.RecalculateTotal();
                _categories.Add(vm);
            }
            ListCategories.ItemsSource = _categories;
        }

        private void OnRuleToggled(RuleVm vm, bool enabled)
        {
            _settings.SetEnabled(vm.Rule, enabled);
            CleanupSettingsService.Save(_settings);
            foreach (var category in _categories)
            {
                if (category.Rules.Contains(vm))
                {
                    category.RecalculateTotal();
                    break;
                }
            }
        }

        private List<CleanupRule> GetSelectedRules()
        {
            return _categories.SelectMany(x => x.Rules)
                .Where(x => x.IsEnabled)
                .Select(x => x.Rule)
                .ToList();
        }

        private void SaveMinAge()
        {
            int value;
            if (!int.TryParse((TextMinAge.Text ?? string.Empty).Trim(), out value) || value < 0)
            {
                value = 24;
            }
            if (value > 720)
            {
                value = 720;
            }
            TextMinAge.Text = value.ToString();
            _settings.MinAgeHours = value;
            CleanupSettingsService.Save(_settings);
        }

        private CleanupOptions CreateOptions()
        {
            return new CleanupOptions
            {
                MinAgeHours = _settings.MinAgeHours,
                SkipCloudPlaceholders = true,
                Token = _cts.Token
            };
        }

        private async void BtnScanCleanup_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            var rules = GetSelectedRules();
            if (rules.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "请先勾选要清理的项目。", "磁盘清理",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SaveMinAge();
            _busy = true;
            _cts = new CancellationTokenSource();
            SetBusyState(true, "cleanup");
            TextCleanupStatus.Text = "正在扫描...";
            try
            {
                var progress = new Progress<CleanupProgress>(UpdateCleanupProgress);
                var options = CreateOptions();
                var summary = await Task.Run(() => CleanupScanner.Scan(rules, options, progress));
                ApplyScanSummary(summary);
                _settings.LastScanUtc = summary.CompletedAtUtc;
                CleanupSettingsService.Save(_settings);
                TextCleanupStatus.Text = string.Format("扫描完成：{0} 项可清理，可释放 {1}。",
                    summary.Results.Count(x => x.Files > 0), ByteSize.Format(summary.TotalBytes));
                TextCleanupSummary.Text = string.Format("本次扫描：可释放 {0}，共 {1:N0} 个文件。点击“开始清理”执行，或切换为“仅模拟”先看结果。",
                    ByteSize.Format(summary.TotalBytes), summary.TotalFiles);
            }
            catch (OperationCanceledException)
            {
                TextCleanupStatus.Text = "扫描已取消。";
            }
            catch (Exception ex)
            {
                TextCleanupStatus.Text = "扫描失败：" + ex.Message;
            }
            finally
            {
                _busy = false;
                SetBusyState(false, null);
            }
        }

        private void UpdateCleanupProgress(CleanupProgress progress)
        {
            if (progress == null)
            {
                return;
            }
            if (progress.Total > 0)
            {
                BarCleanup.IsIndeterminate = false;
                BarCleanup.Value = progress.Percent;
            }
            else
            {
                BarCleanup.IsIndeterminate = true;
            }
            if (!string.IsNullOrEmpty(progress.Message))
            {
                TextCleanupStatus.Text = progress.Message + (progress.Bytes > 0 ? "（" + ByteSize.Format(progress.Bytes) + "）" : string.Empty);
            }
        }

        private void ApplyScanSummary(CleanupScanSummary summary)
        {
            var byId = summary.Results.ToDictionary(x => x.Rule.Id, x => x, StringComparer.OrdinalIgnoreCase);
            foreach (var category in _categories)
            {
                foreach (var vm in category.Rules)
                {
                    CleanupRuleResult result;
                    if (byId.TryGetValue(vm.Rule.Id, out result))
                    {
                        vm.ApplyResult(result);
                    }
                }
                category.RecalculateTotal();
            }
        }

        private DeleteMode GetDeleteMode()
        {
            var item = CboCleanMode.SelectedItem as ComboBoxItem;
            var tag = item == null ? "Recycle" : (item.Tag ?? "Recycle").ToString();
            switch (tag)
            {
                case "Permanent": return DeleteMode.Permanent;
                case "Simulate": return DeleteMode.Simulate;
                default: return DeleteMode.RecycleBin;
            }
        }

        private async void BtnRunCleanup_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            var rules = GetSelectedRules();
            if (rules.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "请先勾选要清理的项目。", "磁盘清理",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SaveMinAge();
            var mode = GetDeleteMode();
            var total = _categories.SelectMany(x => x.Rules).Where(x => x.IsEnabled).Sum(x => x.LastBytes);
            if (mode == DeleteMode.Permanent)
            {
                var answer = MessageBox.Show(Window.GetWindow(this),
                    string.Format("将永久删除选中的 {0} 个项目（约 {1}），无法从回收站恢复。\n\n确定继续？",
                        rules.Count, ByteSize.Format(total)),
                    "永久删除确认", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
                if (answer != MessageBoxResult.OK)
                {
                    return;
                }
            }
            else if (mode == DeleteMode.RecycleBin)
            {
                var answer = MessageBox.Show(Window.GetWindow(this),
                    string.Format("将把选中的 {0} 个项目（约 {1}）移入回收站。\n\n确定继续？",
                        rules.Count, ByteSize.Format(total)),
                    "清理确认", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                if (answer != MessageBoxResult.OK)
                {
                    return;
                }
            }

            if (!ElevationHelper.IsElevated && rules.Any(x => x.NeedsAdmin))
            {
                var answer = MessageBox.Show(Window.GetWindow(this),
                    "选中项目包含需要管理员权限的规则（Windows 临时文件/更新缓存/日志等）。\n当前不是管理员，相关文件可能被跳过。要继续吗？",
                    "权限提示", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
                if (answer != MessageBoxResult.OK)
                {
                    return;
                }
            }

            _busy = true;
            _cts = new CancellationTokenSource();
            SetBusyState(true, "cleanup");
            TextCleanupStatus.Text = mode == DeleteMode.Simulate ? "正在模拟清理..." : "正在清理...";
            try
            {
                var progress = new Progress<CleanupProgress>(UpdateCleanupProgress);
                var options = CreateOptions();
                var result = await Task.Run(() => CleanupEngine.Clean(rules, options, mode, progress));
                foreach (var vm in _categories.SelectMany(x => x.Rules).Where(x => x.IsEnabled))
                {
                    vm.MarkCleaned();
                }
                foreach (var category in _categories)
                {
                    category.RecalculateTotal();
                }

                var text = string.Format("{0}：{1}，{2:N0} 个文件。失败 {3} 个。",
                    mode == DeleteMode.Simulate ? "模拟结果" : "清理完成",
                    ByteSize.Format(result.DeletedBytes), result.DeletedFiles, result.FailedFiles);
                if (!string.IsNullOrEmpty(result.LogPath))
                {
                    text += "\n日志：" + result.LogPath;
                }
                if (result.Errors.Count > 0)
                {
                    text += "\n\n前几条错误：\n" + string.Join("\n", result.Errors.Take(5));
                }
                TextCleanupStatus.Text = text.Replace("\n", " ");
                MessageBox.Show(Window.GetWindow(this), text, "磁盘清理", MessageBoxButton.OK,
                    result.FailedFiles > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
            catch (OperationCanceledException)
            {
                TextCleanupStatus.Text = "清理已取消。";
            }
            catch (Exception ex)
            {
                TextCleanupStatus.Text = "清理失败：" + ex.Message;
            }
            finally
            {
                _busy = false;
                SetBusyState(false, null);
            }
        }

        private void SetBusyState(bool busy, string active)
        {
            BtnScanCleanup.IsEnabled = !busy;
            BtnRunCleanup.IsEnabled = !busy;
            BtnAnalyze.IsEnabled = !busy;
            BtnFindDuplicates.IsEnabled = !busy;
            BtnDeleteDupGroup.IsEnabled = !busy;
            BtnInspectHogs.IsEnabled = !busy;
            BtnCancelCleanup.IsEnabled = busy && active == "cleanup";
            BtnCancelAnalyze.IsEnabled = busy && active == "analyze";
            BtnCancelDuplicates.IsEnabled = busy && active == "duplicates";
            BtnCancelHogs.IsEnabled = busy && active == "hogs";
            BarCleanup.Visibility = busy && active == "cleanup" ? Visibility.Visible : Visibility.Collapsed;
            if (!busy)
            {
                BarCleanup.IsIndeterminate = false;
                BarCleanup.Value = 0;
            }
            else if (active == "cleanup")
            {
                BarCleanup.IsIndeterminate = true;
            }
        }

        private void BtnCancelCleanup_Click(object sender, RoutedEventArgs e)
        {
            CancelCurrent();
        }

        private void CancelCurrent()
        {
            if (_cts != null)
            {
                _cts.Cancel();
            }
        }

        private void BtnAddCustomFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            try
            {
                using (var dialog = new CommonOpenFileDialog())
                {
                    dialog.IsFolderPicker = true;
                    dialog.Title = "选择要加入清理的自定义目录";
                    if (dialog.ShowDialog() != CommonFileDialogResult.Ok)
                    {
                        return;
                    }
                    string error;
                    if (!CleanupSettingsService.TryAddCustomFolder(_settings, dialog.FileName, out error))
                    {
                        MessageBox.Show(Window.GetWindow(this), error, "无法添加目录",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    CleanupSettingsService.Save(_settings);
                    ReloadCategories();
                    TextCleanupStatus.Text = "已添加自定义目录：" + CleanupPathGuard.Normalize(dialog.FileName) +
                                             "（在“高级”分类中，默认勾选）";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(Window.GetWindow(this), ex.Message, "添加目录失败",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnRemoveCustom_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            var button = sender as Button;
            var vm = button == null ? null : button.Tag as RuleVm;
            if (vm == null || !vm.Rule.IsCustom)
            {
                return;
            }
            var answer = MessageBox.Show(Window.GetWindow(this),
                "从清理列表移除自定义目录？\n" + vm.Rule.Description + "\n\n不会删除目录中的任何文件。",
                "移除自定义目录", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (answer != MessageBoxResult.OK)
            {
                return;
            }
            CleanupSettingsService.RemoveCustomFolder(_settings, vm.Rule.Description);
            CleanupSettingsService.Save(_settings);
            ReloadCategories();
            TextCleanupStatus.Text = "已移除自定义目录。";
        }

        private async void BtnAnalyze_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            var roots = GetAnalyzeRoots();
            if (roots.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "请至少勾选一个分析范围。", "磁盘分析",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _busy = true;
            _cts = new CancellationTokenSource();
            SetBusyState(true, "analyze");
            TextAnalyzeStatus.Text = "正在分析...";
            try
            {
                var token = _cts.Token;
                Action<string> status = message => Dispatcher.BeginInvoke(new Action(() =>
                {
                    TextAnalyzeStatus.Text = message;
                }));
                var result = await Task.Run(() => DiskAnalyzer.Analyze(roots, token, status));
                GridLargeFiles.ItemsSource = result.TopFiles.Select(x => new LargeFileVm(x)).ToList();
                GridFileTypes.ItemsSource = result.Types.Select(x => new FileTypeVm(x)).ToList();
                TextAnalyzeStatus.Text = string.Format("分析完成：{0:N0} 个文件，{1}；Top 100 大文件 {2} 个。错误 {3} 次。",
                    result.TotalFiles, ByteSize.Format(result.TotalBytes), result.TopFiles.Count, result.ErrorCount);
            }
            catch (OperationCanceledException)
            {
                TextAnalyzeStatus.Text = "分析已取消。";
            }
            catch (Exception ex)
            {
                TextAnalyzeStatus.Text = "分析失败：" + ex.Message;
            }
            finally
            {
                _busy = false;
                SetBusyState(false, null);
            }
        }

        private void BtnCancelAnalyze_Click(object sender, RoutedEventArgs e)
        {
            CancelCurrent();
        }

        private void GridLargeFiles_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var vm = GridLargeFiles.SelectedItem as LargeFileVm;
            if (vm != null)
            {
                OpenInExplorer(vm.Item.Path);
            }
        }

        private async void BtnFindDuplicates_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            var roots = (TextDupRoots.Text ?? string.Empty)
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => Environment.ExpandEnvironmentVariables(x.Trim()))
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToList();
            if (roots.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "请填写要扫描的目录（分号分隔）。", "重复文件",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var sizeItem = CboDupMinSize.SelectedItem as ComboBoxItem;
            long minSize = 1024 * 1024;
            if (sizeItem != null)
            {
                long.TryParse((sizeItem.Tag ?? string.Empty).ToString(), out minSize);
                if (minSize <= 0)
                {
                    minSize = 1024 * 1024;
                }
            }

            _busy = true;
            _cts = new CancellationTokenSource();
            SetBusyState(true, "duplicates");
            TextDupStatus.Text = "正在扫描重复文件...";
            try
            {
                var token = _cts.Token;
                Action<string> status = message => Dispatcher.BeginInvoke(new Action(() =>
                {
                    TextDupStatus.Text = message;
                }));
                var result = await Task.Run(() => DuplicateFinder.Find(roots, minSize, token, status));
                _duplicateGroups = result.Groups.Select(x => new DuplicateGroupVm(x)).ToList();
                GridDuplicateGroups.ItemsSource = _duplicateGroups;
                GridDuplicateFiles.ItemsSource = null;
                _selectedDuplicateGroup = null;
                TextDupStatus.Text = string.Format("查重完成：{0:N0} 组，可释放 {1}；共扫描 {2:N0} 个文件。",
                    result.Groups.Count, ByteSize.Format(result.WastedBytes), result.ScannedFiles);
            }
            catch (OperationCanceledException)
            {
                TextDupStatus.Text = "查重已取消。";
            }
            catch (Exception ex)
            {
                TextDupStatus.Text = "查重失败：" + ex.Message;
            }
            finally
            {
                _busy = false;
                SetBusyState(false, null);
            }
        }

        private void BtnCancelDuplicates_Click(object sender, RoutedEventArgs e)
        {
            CancelCurrent();
        }

        private void GridDuplicateGroups_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedDuplicateGroup = GridDuplicateGroups.SelectedItem as DuplicateGroupVm;
            if (_selectedDuplicateGroup == null)
            {
                GridDuplicateFiles.ItemsSource = null;
                return;
            }
            GridDuplicateFiles.ItemsSource = _selectedDuplicateGroup.Group.Files
                .Select((x, i) => new DuplicateFileVm(x, i == 0)).ToList();
        }

        private async void BtnDeleteDupGroup_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            if (_selectedDuplicateGroup == null)
            {
                MessageBox.Show(Window.GetWindow(this), "请先选中一组重复文件。", "重复文件",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var group = _selectedDuplicateGroup;
            var answer = MessageBox.Show(Window.GetWindow(this),
                string.Format("将该组的 {0} 个多余副本移入回收站？\n每组第一个文件会保留。\n可释放约 {1}。",
                    group.Group.Files.Count - 1, ByteSize.Format(group.Group.WastedBytes)),
                "删除重复文件", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (answer != MessageBoxResult.OK)
            {
                return;
            }

            _busy = true;
            _cts = new CancellationTokenSource();
            SetBusyState(true, "duplicates");
            try
            {
                var groups = new[] { group.Group };
                var result = await Task.Run(() => DuplicateFinder.DeleteDuplicates(groups, DeleteMode.RecycleBin));
                _duplicateGroups.Remove(group);
                GridDuplicateGroups.ItemsSource = null;
                GridDuplicateGroups.ItemsSource = _duplicateGroups;
                GridDuplicateFiles.ItemsSource = null;
                _selectedDuplicateGroup = null;
                TextDupStatus.Text = string.Format("已回收 {0:N0} 个文件，释放 {1}；失败 {2} 个。",
                    result.DeletedFiles, ByteSize.Format(result.DeletedBytes), result.FailedFiles);
                if (result.Errors.Count > 0)
                {
                    MessageBox.Show(Window.GetWindow(this), string.Join("\n", result.Errors.Take(5)), "部分文件未删除",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                TextDupStatus.Text = "删除失败：" + ex.Message;
            }
            finally
            {
                _busy = false;
                SetBusyState(false, null);
            }
        }

        private void GridDuplicateFiles_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var vm = GridDuplicateFiles.SelectedItem as DuplicateFileVm;
            if (vm != null)
            {
                OpenInExplorer(vm.File.Path);
            }
        }

        private async void BtnInspectHogs_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            _busy = true;
            _cts = new CancellationTokenSource();
            SetBusyState(true, "hogs");
            TextHogStatus.Text = "正在巡检空间大户...";
            try
            {
                var token = _cts.Token;
                var deep = ChkDeepHogs.IsChecked == true;
                Action<string> status = message => Dispatcher.BeginInvoke(new Action(() =>
                {
                    TextHogStatus.Text = message;
                }));
                var report = await Task.Run(() => SpaceHogInspector.Inspect(deep, token, status));
                GridHogs.ItemsSource = report.Items.Select(x => new HogVm(x)).ToList();
                TextHogStatus.Text = string.Format("巡检完成：{0} 项。双击可在资源管理器中定位。", report.Items.Count);
            }
            catch (OperationCanceledException)
            {
                TextHogStatus.Text = "巡检已取消。";
            }
            catch (Exception ex)
            {
                TextHogStatus.Text = "巡检失败：" + ex.Message;
            }
            finally
            {
                _busy = false;
                SetBusyState(false, null);
            }
        }

        private void BtnCancelHogs_Click(object sender, RoutedEventArgs e)
        {
            CancelCurrent();
        }

        private void GridHogs_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var vm = GridHogs.SelectedItem as HogVm;
            if (vm != null)
            {
                OpenInExplorer(vm.Item.Path);
            }
        }

        private void OpenInExplorer(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) && !Directory.Exists(path))
                {
                    return;
                }
                if (File.Exists(path))
                {
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                }
                else
                {
                    Process.Start("explorer.exe", "\"" + path + "\"");
                }
            }
            catch
            {
            }
        }

        public sealed class RuleVm : INotifyPropertyChanged
        {
            private static readonly Brush SafeBackground = MakeBrush("#E8F5E9");
            private static readonly Brush SafeForeground = MakeBrush("#2E7D32");
            private static readonly Brush CautionBackground = MakeBrush("#FFF8E1");
            private static readonly Brush CautionForeground = MakeBrush("#B26A00");
            private static readonly Brush AdvancedBackground = MakeBrush("#FDECEA");
            private static readonly Brush AdvancedForeground = MakeBrush("#C62828");

            private readonly Action<RuleVm, bool> _onToggle;
            private bool _isEnabled;
            private string _sizeText = "未扫描";
            private string _filesText = string.Empty;

            public RuleVm(CleanupRule rule, bool enabled, Action<RuleVm, bool> onToggle)
            {
                Rule = rule;
                _onToggle = onToggle;
                _isEnabled = enabled;
                switch (rule.Risk)
                {
                    case CleanupRisk.Caution:
                        RiskBackground = CautionBackground;
                        RiskForeground = CautionForeground;
                        break;
                    case CleanupRisk.Advanced:
                        RiskBackground = AdvancedBackground;
                        RiskForeground = AdvancedForeground;
                        break;
                    default:
                        RiskBackground = SafeBackground;
                        RiskForeground = SafeForeground;
                        break;
                }
            }

            public CleanupRule Rule { get; private set; }
            public string Name { get { return Rule.Name; } }
            public string Description { get { return Rule.Description; } }
            public string RiskText { get { return Rule.RiskText; } }
            public Brush RiskBackground { get; private set; }
            public Brush RiskForeground { get; private set; }
            public string AdminText { get { return Rule.NeedsAdmin ? "管理员" : string.Empty; } }
            public Visibility CustomVisibility { get { return Rule.IsCustom ? Visibility.Visible : Visibility.Collapsed; } }
            public long LastBytes { get; private set; }

            public bool IsEnabled
            {
                get { return _isEnabled; }
                set
                {
                    if (_isEnabled == value)
                    {
                        return;
                    }
                    _isEnabled = value;
                    Raise("IsEnabled");
                    if (_onToggle != null)
                    {
                        _onToggle(this, value);
                    }
                }
            }

            public string SizeText
            {
                get { return _sizeText; }
                private set { _sizeText = value; Raise("SizeText"); }
            }

            public string FilesText
            {
                get { return _filesText; }
                private set { _filesText = value; Raise("FilesText"); }
            }

            public void ApplyResult(CleanupRuleResult result)
            {
                LastBytes = result.Bytes;
                if (result.Skipped && result.Bytes <= 0)
                {
                    SizeText = "跳过";
                    FilesText = string.IsNullOrEmpty(result.SkipReason) ? string.Empty : result.SkipReason;
                }
                else
                {
                    SizeText = result.Bytes > 0 ? ByteSize.Format(result.Bytes) : "0";
                    FilesText = result.Files + " 个文件";
                }
            }

            public void MarkCleaned()
            {
                if (LastBytes > 0)
                {
                    SizeText = "已清理";
                    FilesText = string.Empty;
                }
                LastBytes = 0;
            }

            public event PropertyChangedEventHandler PropertyChanged;

            private void Raise(string name)
            {
                var handler = PropertyChanged;
                if (handler != null)
                {
                    handler(this, new PropertyChangedEventArgs(name));
                }
            }

            private static Brush MakeBrush(string color)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
                brush.Freeze();
                return brush;
            }
        }

        public sealed class CategoryVm
        {
            public CategoryVm(CleanupCategory category)
            {
                Id = category.Id;
                Name = category.Name;
                Description = category.Description;
                Rules = new ObservableCollection<RuleVm>();
            }

            public string Id { get; private set; }
            public string Name { get; private set; }
            public string Description { get; private set; }
            public ObservableCollection<RuleVm> Rules { get; private set; }
            public string TotalText { get; private set; }

            public void RecalculateTotal()
            {
                var selected = Rules.Where(x => x.IsEnabled).ToList();
                var bytes = selected.Sum(x => x.LastBytes);
                TotalText = bytes > 0
                    ? ByteSize.Format(bytes) + " / " + selected.Count + " 项"
                    : selected.Count + " 项已勾选";
            }
        }

        public sealed class LargeFileVm
        {
            public LargeFileVm(LargeFileItem item)
            {
                Item = item;
            }

            public LargeFileItem Item { get; private set; }
            public string Path { get { return Item.Path; } }
            public string SizeText { get { return ByteSize.Format(Item.Size); } }
            public string ModifiedText { get { return Item.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"); } }
        }

        public sealed class FileTypeVm
        {
            public FileTypeVm(FileTypeSummary summary)
            {
                Summary = summary;
            }

            public FileTypeSummary Summary { get; private set; }
            public string Extension { get { return Summary.Extension; } }
            public string SizeText { get { return ByteSize.Format(Summary.TotalBytes); } }
            public string CountText { get { return Summary.Count.ToString("N0"); } }
        }

        public sealed class DuplicateGroupVm
        {
            public DuplicateGroupVm(DuplicateGroup group)
            {
                Group = group;
            }

            public DuplicateGroup Group { get; private set; }
            public string SizeText { get { return ByteSize.Format(Group.Size); } }
            public string CountText { get { return Group.Files.Count + " 份"; } }
            public string WastedText { get { return ByteSize.Format(Group.WastedBytes); } }
            public string Preview
            {
                get
                {
                    var first = Group.Files.FirstOrDefault();
                    if (first == null)
                    {
                        return string.Empty;
                    }
                    var folder = Path.GetDirectoryName(first.Path) ?? first.Path;
                    if (Group.Files.Count > 1)
                    {
                        var secondFolder = Path.GetDirectoryName(Group.Files[1].Path) ?? string.Empty;
                        if (!string.Equals(folder, secondFolder, StringComparison.OrdinalIgnoreCase))
                        {
                            return folder + "  /  " + secondFolder;
                        }
                    }
                    return folder;
                }
            }
        }

        public sealed class DuplicateFileVm
        {
            public DuplicateFileVm(DuplicateFile file, bool isKept)
            {
                File = file;
                IsKept = isKept;
            }

            public DuplicateFile File { get; private set; }
            public bool IsKept { get; private set; }
            public string Path { get { return IsKept ? File.Path + "（保留）" : File.Path; } }
            public string SizeText { get { return ByteSize.Format(File.Size); } }
            public string ModifiedText { get { return File.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"); } }
        }

        public sealed class HogVm
        {
            public HogVm(SpaceHogItem item)
            {
                Item = item;
            }

            public SpaceHogItem Item { get; private set; }
            public string Title { get { return Item.Title; } }
            public string Detail { get { return Item.Detail; } }
            public string SizeText { get { return ByteSize.Format(Item.Bytes); } }
            public string SeverityText
            {
                get
                {
                    switch (Item.Severity)
                    {
                        case SpaceHogSeverity.Heavy: return "重度";
                        case SpaceHogSeverity.Warning: return "关注";
                        default: return "提示";
                    }
                }
            }
            public string Advice { get { return Item.Advice; } }
        }
    }
}
