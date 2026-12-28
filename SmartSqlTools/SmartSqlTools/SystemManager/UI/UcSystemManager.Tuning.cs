using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SmartSqlTools.SystemManager;

namespace SmartSqlTools.SystemManager.UI
{
    public partial class UcSystemManager
    {
        private List<GamingTweak> _gamingTweaks = new List<GamingTweak>();
        private List<ContextMenuEntry> _contextEntries = new List<ContextMenuEntry>();
        private List<BlockedApp> _blockedApps = new List<BlockedApp>();
        private List<PowerPlanItem> _powerPlans = new List<PowerPlanItem>();
        private DefenderSnapshot _defender;

        private void EnsureTuningSection()
        {
            switch (TabTuning.SelectedIndex)
            {
                case 1:
                    EnsureSection("gaming", LoadGamingAsync);
                    LoadTheme();
                    break;
                case 2:
                    EnsureSection("context", LoadContextMenuAsync);
                    break;
                case 3:
                    EnsureSection("blocker", LoadBlockedAppsAsync);
                    break;
                case 4:
                    EnsureSection("defender", LoadDefenderAsync);
                    break;
                default:
                    EnsureSection("performance", LoadPerformanceAsync);
                    break;
            }
        }

        #region 性能与电源

        private async Task LoadPerformanceAsync()
        {
            await RunAsync("正在读取性能与电源信息...", async token =>
            {
                var snapshot = await Task.Run(() => PerformanceTools.GetSnapshot(), token);
                var plans = await Task.Run(() => PerformanceTools.ListPowerPlans(), token);
                _powerPlans = plans;
                Ui(() => RenderPerformance(snapshot, plans));
            }, text => Ui(() => TextPerfStatus.Text = text));
        }

        private void RenderPerformance(PerformanceSnapshot snapshot, List<PowerPlanItem> plans)
        {
            if (snapshot != null)
            {
                TextPerfStandby.Text = snapshot.StandbyText;
                TextPerfTimer.Text = snapshot.TimerText;
                TextPerfPlan.Text = snapshot.PowerPlan;
            }
            CboPowerPlan.ItemsSource = plans;
            var active = plans.FirstOrDefault(x => x.IsActive);
            if (active != null) CboPowerPlan.SelectedValue = active.Guid;
            TextPerfStatus.Text = "已刷新。待机内存清理是可逆操作；电源计划修改会立即生效。";
        }

        private void BtnPerfRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadPerformanceAsync();
        }

        private async void BtnPurgeStandby_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("将请求 Windows 清理待机内存列表。\n"
                + "这不会关闭程序或删除数据，但短时间内某些程序可能需要重新从磁盘加载。是否继续？"))
            {
                return;
            }
            await RunAsync("正在清理待机内存...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = PerformanceTools.PurgeStandby(out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail("清理失败：" + result.Item2 + "\n（通常需要管理员权限）"));
                    return;
                }
                var snapshot = await Task.Run(() => PerformanceTools.GetSnapshot(), token);
                Ui(() => RenderPerformance(snapshot, _powerPlans));
            });
        }

        private async void BtnPowerApply_Click(object sender, RoutedEventArgs e)
        {
            var guid = CboPowerPlan.SelectedValue as string;
            if (string.IsNullOrEmpty(guid))
            {
                Info("请选择电源计划。");
                return;
            }
            var plan = _powerPlans.FirstOrDefault(x => x.Guid == guid);
            if (!Confirm("将电源计划切换为“" + (plan == null ? guid : plan.Name) + "”。\n"
                + "这会立即改变处理器和设备的节能行为。是否继续？"))
            {
                return;
            }
            await RunAsync("正在应用电源计划...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = PerformanceTools.SetPowerPlan(guid, out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail("应用失败：" + result.Item2));
                    return;
                }
                var plans = await Task.Run(() => PerformanceTools.ListPowerPlans(), token);
                _powerPlans = plans;
                var snapshot = await Task.Run(() => PerformanceTools.GetSnapshot(), token);
                Ui(() => RenderPerformance(snapshot, plans));
            });
        }

        private async void BtnBootEvents_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync("正在读取启动性能事件...", async token =>
            {
                var list = await Task.Run(() => RepairTools.ReadBootEvents(50), token);
                Ui(() =>
                {
                    GridBootEvents.ItemsSource = list;
                    TextPerfStatus.Text = list.Count == 0
                        ? "没有启动性能事件（可能未启用诊断策略）。"
                        : "共 " + list.Count + " 条启动事件。";
                });
            }, text => Ui(() => TextPerfStatus.Text = text));
        }

        #endregion

        #region 游戏与主题

        private async Task LoadGamingAsync()
        {
            await RunAsync("正在读取游戏与响应设置...", async token =>
            {
                var list = await Task.Run(() => GamingTools.Scan(), token);
                _gamingTweaks = list;
                Ui(() =>
                {
                    ListGamingTweaks.ItemsSource = list;
                    TextGamingStatus.Text = "共 " + list.Count + " 项，已启用 "
                        + list.Count(x => x.Enabled) + " 项。修改后请按提示重启。";
                });
            }, text => Ui(() => TextGamingStatus.Text = text));
        }

        private void BtnGamingRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadGamingAsync();
        }

        private async void BtnGamingApply_Click(object sender, RoutedEventArgs e)
        {
            var items = _gamingTweaks.ToList();
            if (items.Count == 0)
            {
                Info("请先刷新设置。");
                return;
            }
            if (!Confirm("将应用 " + items.Count + " 项游戏/响应设置。\n"
                + "部分项需要重启，且可能影响后台录制或网络行为。是否继续？"))
            {
                return;
            }
            await RunAsync("正在应用游戏设置...", async token =>
            {
                var errors = new List<string>();
                var changed = 0;
                foreach (var tweak in items)
                {
                    token.ThrowIfCancellationRequested();
                    string error = null;
                    var ok = await Task.Run(() =>
                    {
                        string e;
                        var r = GamingTools.Set(tweak, tweak.Enabled, out e);
                        error = e;
                        return r;
                    }, token);
                    if (ok) changed++;
                    else errors.Add(tweak.Name + "：" + error);
                }
                var list = await Task.Run(() => GamingTools.Scan(), token);
                _gamingTweaks = list;
                Ui(() =>
                {
                    ListGamingTweaks.ItemsSource = list;
                    TextGamingStatus.Text = "已更新 " + changed + " 项。"
                        + (errors.Count > 0 ? "失败 " + errors.Count + " 项。" : "");
                    if (errors.Count > 0) Fail(string.Join("\n", errors.Take(6)));
                });
            });
        }

        private void LoadTheme()
        {
            try
            {
                _settings = SystemManagerConfigService.Load();
                ChkDarkMode.IsChecked = ThemeTools.IsDarkMode();
                ChkAutoDark.IsChecked = _settings.AutoDarkMode;
                TextDarkStart.Text = string.IsNullOrEmpty(_settings.DarkStart) ? "19:00" : _settings.DarkStart;
                TextDarkEnd.Text = string.IsNullOrEmpty(_settings.DarkEnd) ? "07:00" : _settings.DarkEnd;
                TextThemeStatus.Text = "当前系统主题：" + (ThemeTools.IsDarkMode() ? "深色" : "浅色");
            }
            catch (Exception ex)
            {
                TextThemeStatus.Text = "读取主题失败：" + ex.Message;
            }
        }

        private void BtnThemeApply_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var settings = SystemManagerConfigService.Load();
                var dark = ChkDarkMode.IsChecked == true;
                var auto = ChkAutoDark.IsChecked == true;
                var startText = (TextDarkStart.Text ?? string.Empty).Trim();
                var endText = (TextDarkEnd.Text ?? string.Empty).Trim();
                TimeSpan start;
                TimeSpan end;
                if (auto && (!TimeSpan.TryParse(startText, out start) || !TimeSpan.TryParse(endText, out end)))
                {
                    Info("自动切换时间格式应为 HH:mm，例如 19:00。");
                    return;
                }
                if (auto)
                {
                    TimeSpan.TryParse(startText, out start);
                    TimeSpan.TryParse(endText, out end);
                    var now = DateTime.Now.TimeOfDay;
                    dark = start <= end
                        ? now >= start && now < end
                        : now >= start || now < end;
                    settings.AutoDarkMode = true;
                    settings.DarkStart = startText;
                    settings.DarkEnd = endText;
                }
                else
                {
                    settings.AutoDarkMode = false;
                    settings.DarkStart = startText;
                    settings.DarkEnd = endText;
                }
                if (!ThemeTools.SetDarkMode(dark))
                {
                    Fail("切换主题失败。");
                    return;
                }
                ChkDarkMode.IsChecked = dark;
                _settings = settings;
                SystemManagerConfigService.Save(settings);
                TextThemeStatus.Text = "已切换为" + (dark ? "深色" : "浅色") + "主题"
                    + (auto ? "（按当前时间段自动判断）" : "") + "。";
            }
            catch (Exception ex)
            {
                Fail("应用主题失败：" + ex.Message);
            }
        }

        #endregion

        #region 右键菜单

        private async Task LoadContextMenuAsync()
        {
            await RunAsync("正在扫描右键菜单扩展...", async token =>
            {
                var list = await Task.Run(() => ContextMenuInventory.Scan(), token);
                _contextEntries = list;
                Ui(() =>
                {
                    ApplyContextFilter();
                    TextContextStatus.Text = "共 " + list.Count + " 项，已禁用 "
                        + list.Count(x => !x.Enabled) + " 项。";
                });
            }, text => Ui(() => TextContextStatus.Text = text));
        }

        private void ApplyContextFilter()
        {
            if (GridContextMenu == null) return;
            var query = (TextContextFilter.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(query))
            {
                GridContextMenu.ItemsSource = _contextEntries;
                return;
            }
            GridContextMenu.ItemsSource = _contextEntries.Where(x =>
                Contains(x.Name, query) || Contains(x.Command, query)
                || Contains(x.Scope, query)).ToList();
        }

        private void TextContextFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyContextFilter();
        }

        private void BtnContextRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadContextMenuAsync();
        }

        private void BtnContextEnable_Click(object sender, RoutedEventArgs e)
        {
            ChangeContextMenu(true);
        }

        private void BtnContextDisable_Click(object sender, RoutedEventArgs e)
        {
            ChangeContextMenu(false);
        }

        private async void ChangeContextMenu(bool enabled)
        {
            var items = SelectedItems<ContextMenuEntry>(GridContextMenu);
            if (items.Count == 0)
            {
                Info("请先选择右键菜单项。");
                return;
            }
            if (!Confirm((enabled ? "启用" : "禁用") + " " + items.Count + " 个右键菜单项？\n"
                + (items.Any(x => x.NeedsAdmin) ? "其中包含 HKLM 项，需要管理员权限。" : "")
                ))
            {
                return;
            }
            await RunAsync("正在修改右键菜单...", async token =>
            {
                var errors = new List<string>();
                foreach (var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    string error = null;
                    var ok = await Task.Run(() =>
                    {
                        string e;
                        var r = ContextMenuInventory.SetEnabled(item, enabled, out e);
                        error = e;
                        return r;
                    }, token);
                    if (!ok) errors.Add(item.Name + "：" + error);
                }
                var list = await Task.Run(() => ContextMenuInventory.Scan(), token);
                _contextEntries = list;
                Ui(() =>
                {
                    ApplyContextFilter();
                    TextContextStatus.Text = "已" + (enabled ? "启用" : "禁用") + "选中项。"
                        + (errors.Count > 0 ? "失败 " + errors.Count + " 项。" : "");
                    if (errors.Count > 0) Fail(string.Join("\n", errors.Take(6)));
                });
            });
        }

        #endregion

        #region 应用拦截

        private async Task LoadBlockedAppsAsync()
        {
            await RunAsync("正在读取应用拦截列表...", async token =>
            {
                var list = await Task.Run(() => AppBlockerInventory.Scan(), token);
                _blockedApps = list;
                Ui(() =>
                {
                    GridBlockedApps.ItemsSource = list;
                    TextBlockStatus.Text = "当前拦截 " + list.Count + " 个进程。"
                        + "拦截通过 IFEO 实现，只影响当前机器。";
                });
            }, text => Ui(() => TextBlockStatus.Text = text));
        }

        private void BtnBlockRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadBlockedAppsAsync();
        }

        private async void BtnBlockAdd_Click(object sender, RoutedEventArgs e)
        {
            var exe = (TextBlockExe.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(exe))
            {
                Info("请输入进程名，例如 game.exe。");
                return;
            }
            if (!Confirm("将拦截进程“" + exe + "”。\n\n"
                + "这会让该程序无法启动。不要把系统关键进程或安全软件加入拦截。是否继续？"))
            {
                return;
            }
            await RunAsync("正在设置应用拦截...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = AppBlockerInventory.Block(exe, out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail("拦截失败：" + result.Item2));
                    return;
                }
                Ui(() => TextBlockExe.Text = string.Empty);
                var list = await Task.Run(() => AppBlockerInventory.Scan(), token);
                _blockedApps = list;
                Ui(() =>
                {
                    GridBlockedApps.ItemsSource = list;
                    TextBlockStatus.Text = "已拦截 " + exe + "。";
                });
            });
        }

        private async void BtnBlockRemove_Click(object sender, RoutedEventArgs e)
        {
            var app = Selected<BlockedApp>(GridBlockedApps);
            if (app == null)
            {
                Info("请先选择要解除拦截的程序。");
                return;
            }
            if (!Confirm("将解除对“" + app.ExeName + "”的拦截，使其可以再次运行。是否继续？"))
            {
                return;
            }
            await RunAsync("正在解除应用拦截...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = AppBlockerInventory.Unblock(app.ExeName, out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail("解除失败：" + result.Item2));
                    return;
                }
                var list = await Task.Run(() => AppBlockerInventory.Scan(), token);
                _blockedApps = list;
                Ui(() =>
                {
                    GridBlockedApps.ItemsSource = list;
                    TextBlockStatus.Text = "已解除拦截：" + app.ExeName;
                });
            });
        }

        #endregion

        #region Defender

        private async Task LoadDefenderAsync()
        {
            await RunAsync("正在读取 Defender 状态...", async token =>
            {
                var snapshot = await Task.Run(() => DefenderInventory.GetStatus(), token);
                _defender = snapshot;
                Ui(RenderDefender);
            }, text => Ui(() => TextDefOutput.Text = text));
        }

        private void RenderDefender()
        {
            var snapshot = _defender;
            if (snapshot == null) return;
            TextDefStatus.Text = snapshot.AntivirusEnabled && snapshot.AmServiceEnabled
                ? "服务运行中，防病毒已启用"
                : "服务未完全启用" + (string.IsNullOrEmpty(snapshot.Error) ? "" : "（" + snapshot.Error + "）");
            TextDefRealtime.Text = snapshot.RealtimeText;
            TextDefRealtime.Foreground = MakeBrush(snapshot.RealTimeProtectionEnabled ? "#228b54" : "#d9534f");
            TextDefTamper.Text = snapshot.TamperText;
            TextDefSignature.Text = snapshot.SignatureText;
            TextDefLastScan.Text = "快速扫描：" + (string.IsNullOrEmpty(snapshot.LastQuickScan)
                    ? "从未或未知" : snapshot.LastQuickScan)
                + "    完整扫描：" + (string.IsNullOrEmpty(snapshot.LastFullScan)
                    ? "从未或未知" : snapshot.LastFullScan);
            TextDefOutput.Text = string.IsNullOrEmpty(snapshot.Error) ? "状态读取完成。" : snapshot.Error;
        }

        private void BtnDefRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadDefenderAsync();
        }

        private async void BtnDefQuickScan_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("将启动 Microsoft Defender 快速扫描，可能需要几分钟。是否继续？"))
            {
                return;
            }
            await RunAsync("正在快速扫描...", async token =>
            {
                var result = await Task.Run(() => DefenderInventory.QuickScan(token), token);
                Ui(() =>
                {
                    TextDefOutput.Text = string.IsNullOrEmpty(result.Text)
                        ? "扫描完成。" : result.Text;
                    SetStatus(result.Success ? "快速扫描完成。" : "快速扫描未完成。");
                });
            }, text => Ui(() => TextDefOutput.Text = text));
        }

        private async void BtnDefUpdate_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync("正在更新 Defender 签名...", async token =>
            {
                var result = await Task.Run(() => DefenderInventory.UpdateSignatures(token), token);
                Ui(() =>
                {
                    TextDefOutput.Text = string.IsNullOrEmpty(result.Text)
                        ? "签名更新完成。" : result.Text;
                    SetStatus(result.Success ? "签名更新完成。" : "签名更新未完成。");
                });
                if (result.Success)
                {
                    var snapshot = await Task.Run(() => DefenderInventory.GetStatus(), token);
                    _defender = snapshot;
                    Ui(RenderDefender);
                }
            }, text => Ui(() => TextDefOutput.Text = text));
        }

        private async void BtnDefEnableRealtime_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("将请求开启 Defender 实时保护。\n"
                + "如果启用了第三方安全软件，Defender 可能自动让位。是否继续？"))
            {
                return;
            }
            await RunAsync("正在开启实时保护...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = DefenderInventory.SetRealTime(true, out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail("开启失败：" + result.Item2));
                    return;
                }
                var snapshot = await Task.Run(() => DefenderInventory.GetStatus(), token);
                _defender = snapshot;
                Ui(RenderDefender);
            });
        }

        private void BtnDefOpen_Click(object sender, RoutedEventArgs e)
        {
            string error;
            if (!RepairTools.OpenSettingsPage("windowsdefender", out error))
            {
                Fail("无法打开安全中心：" + error);
            }
        }

        #endregion
    }
}
