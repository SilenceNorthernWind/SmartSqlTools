using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace SmartSqlTools.SystemManager.UI
{
    /// <summary>
    /// 修复与报告：SFC/DISM、Windows 功能入口、事件日志、环境变量、系统报告与设置。
    /// 只调用系统自带工具；不下载、不静默修改系统组件。
    /// </summary>
    public partial class UcSystemManager
    {
        private List<EventLogItem> _events;
        private List<EnvVariable> _envAll;
        private string _lastReportPath;

        private void EnsureRepairSection()
        {
            switch (TabRepair.SelectedIndex)
            {
                case 1:
                    EnsureSection("events", LoadEventsAsync);
                    break;
                case 2:
                    EnsureSection("env", LoadEnvAsync);
                    break;
                case 3:
                    LoadSettingsPage();
                    EnsureSection("report", LoadReportPreviewAsync);
                    break;
                default:
                    break;
            }
        }

        #region 修复与诊断

        private void BtnSfc_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("SFC 校验会扫描系统文件，可能需要 5-20 分钟，并占用较多 CPU。\r\n建议以管理员身份运行本程序。是否继续？"))
            {
                return;
            }
            _ = RunRepairCommandAsync("正在运行 SFC /verifyonly...",
                token => RepairTools.SfcVerify(token));
        }

        private void BtnDismCheck_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("DISM CheckHealth 会快速检查组件存储是否损坏，通常 1-3 分钟。是否继续？"))
            {
                return;
            }
            _ = RunRepairCommandAsync("正在执行 DISM /CheckHealth...",
                token => RepairTools.DismCheckHealth(token));
        }

        private void BtnDismScan_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("DISM ScanHealth 会完整扫描组件存储，可能需要 10-30 分钟。是否继续？"))
            {
                return;
            }
            _ = RunRepairCommandAsync("正在执行 DISM /ScanHealth...",
                token => RepairTools.DismScanHealth(token));
        }

        private async Task RunRepairCommandAsync(string status, Func<System.Threading.CancellationToken, ShellResult> action)
        {
            await RunAsync(status, async token =>
            {
                Ui(() =>
                {
                    TextRepairOutput.Text = "命令已启动，请等待输出...\r\n";
                    TextRepairStatus.Text = status;
                });
                var result = await Task.Run(() => action(token), token);
                Ui(() =>
                {
                    TextRepairOutput.Text = FormatShellOutput(result);
                    TextRepairStatus.Text = result.Success
                        ? "命令执行完成（退出码 0）。"
                        : "命令执行结束：退出码 " + result.ExitCode
                          + (result.TimedOut ? "，已超时" : string.Empty)
                          + (result.Cancelled ? "，已取消" : string.Empty) + "。";
                    TextRepairOutput.ScrollToHome();
                });
            }, text => Ui(() => TextRepairStatus.Text = text));
        }

        private static string FormatShellOutput(ShellResult result)
        {
            if (result == null) return "没有返回结果。";
            var text = result.Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                text = "（命令没有输出）";
            }
            if (result.TimedOut)
            {
                text = "操作超时。\r\n\r\n" + text;
            }
            if (result.Cancelled)
            {
                text = "操作已取消。\r\n\r\n" + text;
            }
            return text;
        }

        private void BtnOpenFeatures_Click(object sender, RoutedEventArgs e)
        {
            string error;
            if (!RepairTools.OpenWindowsFeatures(out error))
            {
                Fail("无法打开 Windows 功能：" + error);
                return;
            }
            TextRepairStatus.Text = "已打开 Windows 功能窗口；启用/关闭功能需要管理员权限。";
        }

        private void BtnEmptyRecycle_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("清空回收站后，其中的文件将无法通过常规方式恢复。是否继续？"))
            {
                return;
            }
            _ = RunAsync("正在清空回收站...", async token =>
            {
                string error = string.Empty;
                var ok = await Task.Run(() =>
                {
                    string e;
                    var r = RepairTools.EmptyRecycleBin(out e);
                    error = e;
                    return r;
                }, token);
                Ui(() =>
                {
                    TextRepairStatus.Text = ok
                        ? "回收站已清空。"
                        : "清空回收站失败：" + (error ?? "未知错误");
                });
            }, text => Ui(() => TextRepairStatus.Text = text));
        }

        private void BtnOpenSettings_Click(object sender, RoutedEventArgs e)
        {
            var item = CboSettingsPage == null ? null : CboSettingsPage.SelectedItem as ComboBoxItem;
            var page = item == null ? "about" : Convert.ToString(item.Tag);
            string error;
            if (!RepairTools.OpenSettingsPage(page, out error))
            {
                Fail("无法打开设置页：" + error);
                return;
            }
            TextRepairStatus.Text = "已打开系统设置页：" + Convert.ToString(item == null ? page : item.Content);
        }

        #endregion

        #region 事件日志

        private int SelectedEventCount()
        {
            var item = CboEventCount == null ? null : CboEventCount.SelectedItem as ComboBoxItem;
            if (item == null) return 200;
            int count;
            return int.TryParse(Convert.ToString(item.Tag), out count) ? count : 200;
        }

        private void BtnEventRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadEventsAsync();
        }

        private async Task LoadEventsAsync()
        {
            var count = SelectedEventCount();
            await RunAsync("正在读取事件日志（最近 " + count + " 条）...", async token =>
            {
                string error = string.Empty;
                var list = await Task.Run(() =>
                {
                    string e;
                    var r = EventLogInventory.Scan(count, out e);
                    error = e;
                    return r;
                }, token);
                _events = list;
                Ui(() =>
                {
                    GridEvents.ItemsSource = list;
                    TextEventStatus.Text = list.Count == 0
                        ? "没有读取到错误/警告事件。" + (string.IsNullOrEmpty(error) ? string.Empty : " " + error)
                        : "最近 " + list.Count + " 条系统/应用错误与警告；只读，不会清除日志。";
                });
            }, text => Ui(() => TextEventStatus.Text = text));
        }

        #endregion

        #region 环境变量

        private string SelectedEnvScope()
        {
            var item = CboEnvScope == null ? null : CboEnvScope.SelectedItem as ComboBoxItem;
            var tag = item == null ? "User" : Convert.ToString(item.Tag);
            return string.Equals(tag, "Machine", StringComparison.OrdinalIgnoreCase) ? "系统" : "当前用户";
        }

        private void CboEnvScope_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_activated || !_shellReady) return;
            if (PageRepair.Visibility != Visibility.Visible) return;
            ApplyEnvFilter();
        }

        private void BtnEnvRefresh_Click(object sender, RoutedEventArgs e)
        {
            _loadedSections.Remove("env");
            _ = LoadEnvAsync();
        }

        private async Task LoadEnvAsync()
        {
            await RunAsync("正在读取环境变量...", async token =>
            {
                var list = await Task.Run(() => EnvironmentVariableInventory.Scan(), token);
                _envAll = list;
                Ui(() =>
                {
                    ApplyEnvFilter();
                    TextEnvValue.Text = string.Empty;
                });
            }, text => Ui(() => TextEnvStatus.Text = text));
        }

        private void ApplyEnvFilter()
        {
            if (GridEnv == null) return;
            var scope = SelectedEnvScope();
            var list = (_envAll ?? new List<EnvVariable>())
                .Where(v => string.Equals(v.Scope, scope, StringComparison.OrdinalIgnoreCase)).ToList();
            GridEnv.ItemsSource = list;
            TextEnvStatus.Text = scope + " 变量共 " + list.Count + " 项；"
                + (scope == "系统" ? "修改系统变量通常需要管理员权限。" : "只影响当前用户。")
                + "关键变量不允许清空或删除。";
        }

        private void GridEnv_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var item = Selected<EnvVariable>(GridEnv);
            TextEnvValue.Text = item == null ? string.Empty : (item.Value ?? string.Empty);
        }

        private void BtnEnvSave_Click(object sender, RoutedEventArgs e)
        {
            var item = Selected<EnvVariable>(GridEnv);
            if (item == null)
            {
                Info("请先在列表中选择一个环境变量。");
                return;
            }
            var value = TextEnvValue.Text ?? string.Empty;
            if (string.Equals(value, item.Value ?? string.Empty, StringComparison.Ordinal))
            {
                TextEnvStatus.Text = "值没有变化，未写入。";
                return;
            }
            if (item.Scope == "系统" && !IntegrityService.IsAdministrator())
            {
                Fail("修改系统环境变量需要管理员权限。请以管理员身份重新启动 SmartSqlTools。");
                return;
            }
            if (string.IsNullOrEmpty(value) && (item.Name == "Path" || item.Name == "windir"
                || item.Name == "SystemRoot" || item.Name == "SystemDrive" || item.Name == "TEMP"
                || item.Name == "TMP" || item.Name == "USERPROFILE"))
            {
                Fail("这是系统关键变量，不能清空。");
                return;
            }
            if (!Confirm("即将修改 " + item.Scope + " 环境变量 " + item.Name + "。\r\n"
                + "已打开的程序不会立即生效，新启动的进程会使用新值。是否继续？"))
            {
                return;
            }
            _ = SaveEnvAsync(item, value);
        }

        private async Task SaveEnvAsync(EnvVariable item, string value)
        {
            await RunAsync("正在写入环境变量 " + item.Name + "...", async token =>
            {
                string error = string.Empty;
                var ok = await Task.Run(() =>
                {
                    string e;
                    var r = EnvironmentVariableInventory.Set(item.Scope, item.Name, value, out e);
                    error = e;
                    return r;
                }, token);
                Ui(() =>
                {
                    if (ok)
                    {
                        TextEnvStatus.Text = "已保存 " + item.Scope + " 环境变量 " + item.Name + "。";
                        item.Value = value;
                    }
                    else
                    {
                        TextEnvStatus.Text = "保存失败：" + (error ?? "未知错误");
                    }
                });
                if (ok)
                {
                    var list = await Task.Run(() => EnvironmentVariableInventory.Scan(), token);
                    _envAll = list;
                    Ui(ApplyEnvFilter);
                }
            }, text => Ui(() => TextEnvStatus.Text = text));
        }

        private void BtnEnvDelete_Click(object sender, RoutedEventArgs e)
        {
            var item = Selected<EnvVariable>(GridEnv);
            if (item == null)
            {
                Info("请先在列表中选择一个环境变量。");
                return;
            }
            if (!Confirm("确定删除 " + item.Scope + " 环境变量 " + item.Name + " 吗？\r\n"
                + "删除后可能影响依赖它的程序，且不会自动备份。"))
            {
                return;
            }
            _ = DeleteEnvAsync(item);
        }

        private async Task DeleteEnvAsync(EnvVariable item)
        {
            await RunAsync("正在删除环境变量 " + item.Name + "...", async token =>
            {
                string error = string.Empty;
                var ok = await Task.Run(() =>
                {
                    string e;
                    var r = EnvironmentVariableInventory.Delete(item.Scope, item.Name, out e);
                    error = e;
                    return r;
                }, token);
                Ui(() =>
                {
                    TextEnvStatus.Text = ok
                        ? "已删除 " + item.Scope + " 环境变量 " + item.Name + "。"
                        : "删除失败：" + (error ?? "未知错误");
                });
                if (ok)
                {
                    var list = await Task.Run(() => EnvironmentVariableInventory.Scan(), token);
                    _envAll = list;
                    Ui(() =>
                    {
                        ApplyEnvFilter();
                        TextEnvValue.Text = string.Empty;
                    });
                }
            }, text => Ui(() => TextEnvStatus.Text = text));
        }

        #endregion

        #region 报告与设置

        private void LoadSettingsPage()
        {
            try
            {
                _settings = SystemManagerConfigService.Load();
                ChkSetDashboard.IsChecked = _settings.EnableDashboard;
                ChkSetUnsigned.IsChecked = _settings.ShowUnsignedNotice;
                ChkSetBrowserTune.IsChecked = _settings.CleanBrowserOnTuneUp;
                ChkSetRecycleTune.IsChecked = _settings.EmptyRecycleOnTuneUp;
                ChkSetAutoDark.IsChecked = _settings.AutoDarkMode;
                TextSetDarkStart.Text = string.IsNullOrEmpty(_settings.DarkStart) ? "19:00" : _settings.DarkStart;
                TextSetDarkEnd.Text = string.IsNullOrEmpty(_settings.DarkEnd) ? "07:00" : _settings.DarkEnd;
                TextSettingsStatus.Text = "设置保存在 " + SystemManagerConfigService.SettingsPath;
            }
            catch (Exception ex)
            {
                TextSettingsStatus.Text = "读取设置失败：" + ex.Message;
            }
        }

        private async Task LoadReportPreviewAsync()
        {
            await RunAsync("正在生成系统报告预览...", async token =>
            {
                var text = await Task.Run(() => SystemReportService.BuildTextReport(), token);
                Ui(() =>
                {
                    const int limit = 12000;
                    TextReportPreview.Text = text.Length > limit
                        ? text.Substring(0, limit) + "\r\n\r\n…（预览已截断，保存后可查看完整内容）"
                        : text;
                    TextReportPreview.ScrollToHome();
                    TextReportStatus.Text = "预览已生成（" + text.Length + " 字符），保存时不包含隐私文件内容。";
                });
            }, text => Ui(() => TextReportStatus.Text = text));
        }

        private void BtnReportRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadReportPreviewAsync();
        }

        private void BtnReportSaveHtml_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存系统报告（HTML）",
                Filter = "HTML 报告|*.html|所有文件|*.*",
                FileName = Path.GetFileName(SystemReportService.GetDefaultReportPath()),
                AddExtension = true,
                DefaultExt = ".html"
            };
            if (dialog.ShowDialog() != true) return;
            SaveReport(dialog.FileName, true);
        }

        private void BtnReportSaveText_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存系统报告（文本）",
                Filter = "文本报告|*.txt|所有文件|*.*",
                FileName = "SmartSqlTools-系统报告-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
                AddExtension = true,
                DefaultExt = ".txt"
            };
            if (dialog.ShowDialog() != true) return;
            SaveReport(dialog.FileName, false);
        }

        private void SaveReport(string path, bool html)
        {
            string error = string.Empty;
            var ok = SystemReportService.SaveReport(path, html, out error);
            if (!ok)
            {
                TextReportStatus.Text = "保存失败：" + error;
                Fail("保存报告失败：" + error);
                return;
            }
            _lastReportPath = path;
            TextReportStatus.Text = "报告已保存：" + path;
        }

        private void BtnReportOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            var path = _lastReportPath;
            if (string.IsNullOrEmpty(path))
            {
                path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            }
            if (string.IsNullOrEmpty(path))
            {
                path = SystemManagerConfigService.SettingsPath;
            }
            RevealPath(path);
        }

        private void BtnSettingsSave_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var settings = SystemManagerConfigService.Load();
                var auto = ChkSetAutoDark.IsChecked == true;
                var startText = (TextSetDarkStart.Text ?? string.Empty).Trim();
                var endText = (TextSetDarkEnd.Text ?? string.Empty).Trim();
                TimeSpan start;
                TimeSpan end;
                if (auto && (!TimeSpan.TryParse(startText, out start) || !TimeSpan.TryParse(endText, out end)))
                {
                    Info("自动切换时间格式应为 HH:mm，例如 19:00。");
                    return;
                }
                settings.EnableDashboard = ChkSetDashboard.IsChecked == true;
                settings.ShowUnsignedNotice = ChkSetUnsigned.IsChecked == true;
                settings.CleanBrowserOnTuneUp = ChkSetBrowserTune.IsChecked == true;
                settings.EmptyRecycleOnTuneUp = ChkSetRecycleTune.IsChecked == true;
                settings.AutoDarkMode = auto;
                settings.DarkStart = string.IsNullOrEmpty(startText) ? "19:00" : startText;
                settings.DarkEnd = string.IsNullOrEmpty(endText) ? "07:00" : endText;
                if (auto)
                {
                    TimeSpan.TryParse(settings.DarkStart, out start);
                    TimeSpan.TryParse(settings.DarkEnd, out end);
                    var now = DateTime.Now.TimeOfDay;
                    var dark = start <= end ? now >= start && now < end : now >= start || now < end;
                    ThemeTools.SetDarkMode(dark);
                }
                _settings = settings;
                SystemManagerConfigService.Save(settings);
                TextSettingsStatus.Text = "设置已保存到 " + SystemManagerConfigService.SettingsPath
                    + (auto ? "，并已按当前时间段应用主题。" : "。");
            }
            catch (Exception ex)
            {
                TextSettingsStatus.Text = "保存设置失败：" + ex.Message;
            }
        }

        #endregion
    }
}
