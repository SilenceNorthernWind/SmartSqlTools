using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using SmartSqlTools.SystemManager;
using SmartSqlTools.Tools3000.Cleanup;
using SmartSqlTools.UserControl;

namespace SmartSqlTools.SystemManager.UI
{
    public partial class UcSystemManager
    {
        private List<PrivacyToggle> _privacyToggles = new List<PrivacyToggle>();
        private HashSet<string> _privacyOriginal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<BrowserCleanupItem> _browserItems = new List<BrowserCleanupItem>();
        private List<BrokenShortcut> _shortcuts = new List<BrokenShortcut>();
        private readonly ObservableCollection<string> _shredPaths = new ObservableCollection<string>();

        private void EnsureCleanupSection()
        {
            switch (TabCleanup.SelectedIndex)
            {
                case 0:
                    EnsureDiskCleanupHost();
                    break;
                case 1:
                    EnsureSection("privacy", LoadPrivacyAsync);
                    break;
                case 2:
                    EnsureSection("browser", LoadBrowserAsync);
                    break;
                case 3:
                    EnsureSection("shortcuts", LoadShortcutsAsync);
                    break;
            }
        }

        private void EnsureDiskCleanupHost()
        {
            if (HostDiskCleanup.Content == null)
            {
                HostDiskCleanup.Content = new UcDiskCleanup();
            }
        }

        #region 隐私

        private async Task LoadPrivacyAsync()
        {
            await RunAsync("正在读取隐私设置...", async token =>
            {
                var list = await Task.Run(() => PrivacyInventory.Scan(), token);
                _privacyToggles = list;
                _privacyOriginal = new HashSet<string>(
                    list.Where(x => x.IsEnabled).Select(x => x.Id), StringComparer.OrdinalIgnoreCase);
                Ui(() =>
                {
                    ListPrivacy.ItemsSource = list;
                    TextPrivacyStatus.Text = "共 " + list.Count + " 项，已保护 "
                        + _privacyOriginal.Count + " 项。账本："
                        + Path.Combine(IntegrityService.DataDirectory, "PrivacyLedger.json");
                });
            }, text => Ui(() => TextPrivacyStatus.Text = text));
        }

        private void BtnPrivacyRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadPrivacyAsync();
        }

        private async void BtnPrivacyApply_Click(object sender, RoutedEventArgs e)
        {
            var toggles = _privacyToggles.ToList();
            var original = new HashSet<string>(_privacyOriginal, StringComparer.OrdinalIgnoreCase);
            if (toggles.Count == 0)
            {
                Info("请先刷新隐私设置。");
                return;
            }
            await RunAsync("正在应用隐私设置...", async token =>
            {
                var errors = new List<string>();
                var changed = 0;
                foreach (var toggle in toggles)
                {
                    token.ThrowIfCancellationRequested();
                    var desired = toggle.IsEnabled;
                    var wasProtected = original.Contains(toggle.Id);
                    if (desired == wasProtected) continue;
                    string error = null;
                    var ok = await Task.Run(() =>
                    {
                        string e;
                        var r = PrivacyInventory.Set(toggle, desired, out e);
                        error = e;
                        return r;
                    }, token);
                    if (ok) changed++;
                    else errors.Add(toggle.Name + "：" + error);
                }
                await LoadPrivacyCoreAsync(token);
                Ui(() =>
                {
                    TextPrivacyStatus.Text = "已更新 " + changed + " 项。"
                        + (errors.Count > 0 ? "失败 " + errors.Count + " 项。" : "");
                    if (errors.Count > 0)
                    {
                        Fail("部分隐私设置未能写入（通常需要管理员权限）：\n"
                            + string.Join("\n", errors.Take(6)));
                    }
                });
            });
        }

        private async Task LoadPrivacyCoreAsync(CancellationToken token)
        {
            var list = await Task.Run(() => PrivacyInventory.Scan(), token);
            _privacyToggles = list;
            _privacyOriginal = new HashSet<string>(
                list.Where(x => x.IsEnabled).Select(x => x.Id), StringComparer.OrdinalIgnoreCase);
            Ui(() =>
            {
                ListPrivacy.ItemsSource = list;
                TextPrivacyStatus.Text = "共 " + list.Count + " 项，已保护 "
                    + _privacyOriginal.Count + " 项。";
            });
        }

        private async void BtnPrivacyRestore_Click(object sender, RoutedEventArgs e)
        {
            if (_privacyToggles.Count == 0)
            {
                Info("请先刷新隐私设置。");
                return;
            }
            if (!Confirm("将撤销由本工具设置的隐私保护，并尽量恢复修改前的值。\n"
                + "没有账本记录的项目会回到 Windows 默认行为。是否继续？"))
            {
                return;
            }
            var original = _privacyToggles.Where(x => _privacyOriginal.Contains(x.Id)).ToList();
            if (original.Count == 0)
            {
                Info("当前没有由本工具设置的隐私保护项。");
                return;
            }
            await RunAsync("正在撤销隐私保护...", async token =>
            {
                var errors = new List<string>();
                foreach (var toggle in original)
                {
                    token.ThrowIfCancellationRequested();
                    string error = null;
                    var ok = await Task.Run(() =>
                    {
                        string e;
                        var r = PrivacyInventory.Set(toggle, false, out e);
                        error = e;
                        return r;
                    }, token);
                    if (!ok) errors.Add(toggle.Name + "：" + error);
                }
                await LoadPrivacyCoreAsync(token);
                Ui(() =>
                {
                    if (errors.Count > 0)
                    {
                        Fail("部分项目未能恢复：\n" + string.Join("\n", errors.Take(6)));
                    }
                    else
                    {
                        SetStatus("隐私保护已撤销。");
                    }
                });
            });
        }

        #endregion

        #region 浏览器

        private async Task LoadBrowserAsync()
        {
            await RunAsync("正在扫描浏览器缓存...", async token =>
            {
                var list = await Task.Run(() => BrowserCleaner.Scan(), token);
                _browserItems = list;
                var total = list.Where(x => x.Selected).Sum(x => x.Bytes);
                Ui(() =>
                {
                    GridBrowser.ItemsSource = list;
                    TextBrowserStatus.Text = "共 " + list.Count + " 项，默认勾选约 "
                        + SystemManagerFormat.Bytes(total) + "。敏感项默认不勾选。";
                });
            }, text => Ui(() => TextBrowserStatus.Text = text));
        }

        private void BtnBrowserScan_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadBrowserAsync();
        }

        private DeleteMode SelectedBrowserMode()
        {
            var tag = (CboBrowserMode.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.Equals(tag, "Permanent", StringComparison.OrdinalIgnoreCase)) return DeleteMode.Permanent;
            if (string.Equals(tag, "Simulate", StringComparison.OrdinalIgnoreCase)) return DeleteMode.Simulate;
            return DeleteMode.RecycleBin;
        }

        private async void BtnBrowserClean_Click(object sender, RoutedEventArgs e)
        {
            var selected = _browserItems.Where(x => x.Selected).ToList();
            if (selected.Count == 0)
            {
                Info("请先扫描并勾选要清理的项目。");
                return;
            }
            var mode = SelectedBrowserMode();
            var modeText = mode == DeleteMode.Permanent ? "永久删除"
                : mode == DeleteMode.Simulate ? "仅模拟" : "移到回收站";
            var sensitive = selected.Count(x => x.Sensitive);
            if (!Confirm("将清理 " + selected.Count + " 项浏览器数据，方式：" + modeText + "。\n"
                + (sensitive > 0 ? "其中包含 " + sensitive + " 个敏感项（Cookie/登录状态），清理后可能需要重新登录。\n" : "")
                + "清理前请关闭浏览器。是否继续？"))
            {
                return;
            }
            await RunAsync("正在清理浏览器数据...", async token =>
            {
                var result = await Task.Run(() => BrowserCleaner.Clean(selected, mode, token), token);
                var list = await Task.Run(() => BrowserCleaner.Scan(), token);
                _browserItems = list;
                Ui(() =>
                {
                    GridBrowser.ItemsSource = list;
                    TextBrowserStatus.Text = result.Summary
                        + (result.Failed > 0 ? " 失败 " + result.Failed + " 项。" : "");
                    if (result.Errors.Count > 0)
                    {
                        Info(result.Summary + "\n\n" + string.Join("\n", result.Errors.Take(6)));
                    }
                });
            });
        }

        #endregion

        #region 快捷方式

        private async Task LoadShortcutsAsync()
        {
            await RunAsync("正在扫描失效快捷方式...", async token =>
            {
                var list = await Task.Run(() => ShortcutCleaner.Scan(), token);
                _shortcuts = list;
                Ui(() =>
                {
                    GridShortcuts.ItemsSource = list;
                    TextShortcutStatus.Text = "发现 " + list.Count + " 个失效快捷方式。"
                        + "扫描范围：" + string.Join("；", ShortcutCleaner.Roots());
                });
            }, text => Ui(() => TextShortcutStatus.Text = text));
        }

        private void BtnShortcutScan_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadShortcutsAsync();
        }

        private void BtnShortcutRecycle_Click(object sender, RoutedEventArgs e)
        {
            _ = DeleteShortcutsAsync(false);
        }

        private void BtnShortcutPermanent_Click(object sender, RoutedEventArgs e)
        {
            _ = DeleteShortcutsAsync(true);
        }

        private async Task DeleteShortcutsAsync(bool permanent)
        {
            var items = SelectedItems<BrokenShortcut>(GridShortcuts);
            if (items.Count == 0)
            {
                Info("请先选择要删除的快捷方式。");
                return;
            }
            if (!Confirm("将" + (permanent ? "永久删除" : "移到回收站") + " " + items.Count
                + " 个失效快捷方式。\n" + (permanent ? "永久删除不可恢复。\n" : "")
                + "是否继续？"))
            {
                return;
            }
            await RunAsync("正在删除快捷方式...", async token =>
            {
                var errors = new List<string>();
                var deleted = 0;
                foreach (var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    string error;
                    if (ShortcutCleaner.Delete(item, permanent, out error)) deleted++;
                    else errors.Add(item.Path + "：" + error);
                }
                var list = await Task.Run(() => ShortcutCleaner.Scan(), token);
                _shortcuts = list;
                Ui(() =>
                {
                    GridShortcuts.ItemsSource = list;
                    TextShortcutStatus.Text = "已删除 " + deleted + " 个快捷方式。"
                        + (errors.Count > 0 ? "失败 " + errors.Count + " 个。" : "");
                    if (errors.Count > 0) Fail(string.Join("\n", errors.Take(6)));
                });
            });
        }

        #endregion

        #region 文件粉碎

        private void BtnShredAddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要粉碎的文件",
                Multiselect = true,
                Filter = "所有文件|*.*"
            };
            if (dialog.ShowDialog() != true) return;
            foreach (var file in dialog.FileNames)
            {
                if (!_shredPaths.Contains(file)) _shredPaths.Add(file);
            }
            ListShredPaths.ItemsSource = _shredPaths;
            TextShredStatus.Text = "已加入 " + _shredPaths.Count + " 个路径。粉碎不可恢复。";
        }

        private void BtnShredAddFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new CommonOpenFileDialog { IsFolderPicker = true, Title = "选择要粉碎的文件夹" })
            {
                if (dialog.ShowDialog() != CommonFileDialogResult.Ok) return;
                var folder = dialog.FileName;
                if (!_shredPaths.Contains(folder)) _shredPaths.Add(folder);
                ListShredPaths.ItemsSource = _shredPaths;
                TextShredStatus.Text = "已加入文件夹：" + folder + "。将递归粉碎其中的文件。";
            }
        }

        private void BtnShredClear_Click(object sender, RoutedEventArgs e)
        {
            _shredPaths.Clear();
            ListShredPaths.ItemsSource = _shredPaths;
            TextShredStatus.Text = "列表已清空。";
        }

        private async void BtnShredRun_Click(object sender, RoutedEventArgs e)
        {
            if (_shredPaths.Count == 0)
            {
                Info("请先添加要粉碎的文件或文件夹。");
                return;
            }
            var passes = 2;
            var tag = (CboShredPasses.SelectedItem as ComboBoxItem)?.Tag as string;
            if (!int.TryParse(tag, out passes)) passes = 2;
            var paths = _shredPaths.ToList();
            if (!Confirm("文件粉碎不可恢复。\n\n将对 " + paths.Count + " 个路径执行 " + passes
                + " 次随机覆写后删除。\n是否继续？"))
            {
                return;
            }
            if (!Confirm("再次确认：立即开始粉碎这些数据？"))
            {
                return;
            }
            await RunAsync("正在粉碎文件...", async token =>
            {
                var result = await Task.Run(() => FileShredder.Shred(paths, passes, token, message =>
                {
                    Ui(() => TextShredStatus.Text = message);
                }), token);
                Ui(() =>
                {
                    TextShredStatus.Text = result.Summary
                        + (result.Errors.Count > 0 ? " 部分路径失败。" : "");
                    if (result.Errors.Count > 0)
                    {
                        Info(result.Summary + "\n\n" + string.Join("\n", result.Errors.Take(6)));
                    }
                    _shredPaths.Clear();
                    ListShredPaths.ItemsSource = _shredPaths;
                });
            }, text => Ui(() => TextShredStatus.Text = text));
        }

        #endregion
    }
}
