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
        private List<StartupItem> _startups = new List<StartupItem>();
        private List<ServiceItem> _services = new List<ServiceItem>();
        private List<ProcessItem> _processes = new List<ProcessItem>();
        private List<InstalledApp> _apps = new List<InstalledApp>();
        private List<AppxPackageItem> _storeApps = new List<AppxPackageItem>();
        private List<DriverItem> _drivers = new List<DriverItem>();
        private List<ScheduledTaskItem> _tasks = new List<ScheduledTaskItem>();
        private List<RestorePointItem> _restorePoints = new List<RestorePointItem>();
        private List<WindowsUpdateItem> _updates = new List<WindowsUpdateItem>();

        #region 启动与服务

        private void EnsureStartupSection()
        {
            if (TabStartup.SelectedIndex == 1)
            {
                EnsureSection("services", LoadServicesAsync);
            }
            else
            {
                EnsureSection("startup", LoadStartupAsync);
            }
        }

        private async Task LoadStartupAsync()
        {
            await RunAsync("正在扫描启动项并检查签名...", async token =>
            {
                var list = await Task.Run(() => StartupInventory.Scan(true), token);
                _startups = list;
                Ui(() =>
                {
                    ApplyStartupFilter();
                    TextStartupStatus.Text = "共 " + list.Count + " 项，已启用 "
                        + list.Count(x => x.Enabled) + " 项。RunOnce 与组策略项不能在这里禁用。";
                });
                SetStatus("启动项扫描完成。");
            }, text => Ui(() => TextStartupStatus.Text = text));
        }

        private void TextStartupFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyStartupFilter();
        }

        private void ApplyStartupFilter()
        {
            if (GridStartups == null) return;
            var query = (TextStartupFilter.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(query))
            {
                GridStartups.ItemsSource = _startups;
                return;
            }
            GridStartups.ItemsSource = _startups.Where(x =>
                Contains(x.Name, query) || Contains(x.Publisher, query)
                || Contains(x.Command, query) || Contains(x.Source, query)).ToList();
        }

        private void BtnStartupRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadStartupAsync();
        }

        private void BtnStartupEnable_Click(object sender, RoutedEventArgs e)
        {
            SetStartupEnabled(true);
        }

        private void BtnStartupDisable_Click(object sender, RoutedEventArgs e)
        {
            SetStartupEnabled(false);
        }

        private void SetStartupEnabled(bool enabled)
        {
            var items = SelectedItems<StartupItem>(GridStartups);
            if (items.Count == 0)
            {
                Info("请先选择启动项。");
                return;
            }
            var errors = new List<string>();
            var changed = 0;
            foreach (var item in items)
            {
                string error;
                if (StartupInventory.SetEnabled(item, enabled, out error)) changed++;
                else errors.Add(item.Name + "：" + error);
            }
            GridStartups.Items.Refresh();
            TextStartupStatus.Text = "已" + (enabled ? "启用" : "禁用") + " " + changed + " 项。"
                + (errors.Count > 0 ? "失败 " + errors.Count + " 项。" : "");
            if (errors.Count > 0)
            {
                Fail("部分启动项未能修改：\n" + string.Join("\n", errors.Take(6)));
            }
        }

        private void BtnStartupOpen_Click(object sender, RoutedEventArgs e)
        {
            var item = Selected<StartupItem>(GridStartups);
            if (item == null)
            {
                Info("请先选择启动项。");
                return;
            }
            var path = item.FilePath;
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            {
                var fileName = CommandLineUtil.ResolveExecutable(item.Command);
                path = System.IO.File.Exists(fileName) ? fileName : null;
            }
            if (string.IsNullOrEmpty(path))
            {
                Info("无法解析该启动项的可执行文件。\n" + item.Command);
                return;
            }
            RevealPath(path);
        }

        private void EnsureServicesSection()
        {
            EnsureSection("services", LoadServicesAsync);
        }

        private async Task LoadServicesAsync()
        {
            await RunAsync("正在扫描 Windows 服务...", async token =>
            {
                var list = await ScanServicesAsync(token);
                Ui(() => TextServiceStatus.Text = "共 " + list.Count + " 个服务，运行中 "
                    + list.Count(x => x.Status == "运行中") + " 个。");
                SetStatus("服务扫描完成。");
            }, text => Ui(() => TextServiceStatus.Text = text));
        }

        private async Task<List<ServiceItem>> ScanServicesAsync(CancellationToken token)
        {
            var list = await Task.Run(() => ServiceInventory.Scan(true), token);
            _services = list;
            Ui(ApplyServiceFilter);
            return list;
        }

        private void ApplyServiceFilter()
        {
            if (GridServices == null) return;
            var query = (TextServiceFilter.Text ?? string.Empty).Trim();
            var thirdParty = ChkServiceThirdParty.IsChecked == true;
            IEnumerable<ServiceItem> source = _services;
            if (thirdParty)
            {
                source = source.Where(x => !x.IsMicrosoft && !x.IsCritical);
            }
            if (!string.IsNullOrEmpty(query))
            {
                source = source.Where(x => Contains(x.DisplayName, query) || Contains(x.Name, query)
                    || Contains(x.Description, query));
            }
            GridServices.ItemsSource = source.ToList();
        }

        private void TextServiceFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyServiceFilter();
        }

        private void ChkServiceThirdParty_Changed(object sender, RoutedEventArgs e)
        {
            ApplyServiceFilter();
        }

        private void BtnServiceRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadServicesAsync();
        }

        private void BtnServiceStart_Click(object sender, RoutedEventArgs e)
        {
            ChangeServiceState(true);
        }

        private void BtnServiceStop_Click(object sender, RoutedEventArgs e)
        {
            ChangeServiceState(false);
        }

        private async void ChangeServiceState(bool start)
        {
            var service = Selected<ServiceItem>(GridServices);
            if (service == null)
            {
                Info("请先选择服务。");
                return;
            }
            if (service.IsCritical)
            {
                Info("该服务被标记为系统关键服务，不在这里操作。");
                return;
            }
            if (!Confirm((start ? "启动" : "停止") + "服务“" + service.DisplayName + "”？\n\n"
                + (start ? "启动服务可能会改变系统当前状态。" : "停止服务可能导致依赖它的功能不可用。")
                + "是否继续？"))
            {
                return;
            }
            var name = service.Name;
            await RunAsync("正在" + (start ? "启动" : "停止") + "服务...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = start
                        ? ServiceInventory.StartService(name, out error)
                        : ServiceInventory.StopService(name, out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail(result.Item2));
                    return;
                }
                await ScanServicesAsync(token);
                Ui(() => TextServiceStatus.Text = "服务“" + service.DisplayName + "”已"
                    + (start ? "启动" : "停止") + "。");
            });
        }

        private void BtnServiceAuto_Click(object sender, RoutedEventArgs e)
        {
            ChangeServiceStartType("auto", "自动");
        }

        private void BtnServiceManual_Click(object sender, RoutedEventArgs e)
        {
            ChangeServiceStartType("demand", "手动");
        }

        private void BtnServiceDisable_Click(object sender, RoutedEventArgs e)
        {
            ChangeServiceStartType("disabled", "禁用");
        }

        private async void ChangeServiceStartType(string mode, string label)
        {
            var service = Selected<ServiceItem>(GridServices);
            if (service == null)
            {
                Info("请先选择服务。");
                return;
            }
            if (service.IsCritical)
            {
                Info("该服务被标记为系统关键服务，不在这里修改启动类型。");
                return;
            }
            if (!Confirm("将服务“" + service.DisplayName + "”的启动类型改为“" + label + "”。\n"
                + (mode == "disabled" ? "禁用后依赖它的功能可能无法使用。" : "")
                + "是否继续？"))
            {
                return;
            }
            var name = service.Name;
            await RunAsync("正在修改服务启动类型...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = ServiceInventory.SetStartType(name, mode, out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail(result.Item2));
                    return;
                }
                await ScanServicesAsync(token);
                Ui(() => TextServiceStatus.Text = "服务“" + service.DisplayName + "”启动类型已改为" + label + "。");
            });
        }

        #endregion

        #region 应用与进程

        private void EnsureAppsSection()
        {
            switch (TabApps.SelectedIndex)
            {
                case 1:
                    EnsureSection("apps", LoadAppsAsync);
                    break;
                case 2:
                    EnsureSection("store", LoadStoreAppsAsync);
                    break;
                case 3:
                    EnsureSection("drivers", LoadDriversAsync);
                    break;
                default:
                    EnsureSection("processes", LoadProcessesAsync);
                    break;
            }
        }

        private async Task LoadProcessesAsync()
        {
            var withSignatures = ChkProcessSignature.IsChecked == true;
            await RunAsync("正在扫描进程" + (withSignatures ? "并检查签名" : "") + "...", async token =>
            {
                var list = await Task.Run(() => ProcessInventory.Scan(withSignatures), token);
                _processes = list;
                Ui(() =>
                {
                    ApplyProcessFilter();
                    TextProcessStatus.Text = "共 " + list.Count + " 个进程。受保护进程会显示但不会被结束。";
                });
                SetStatus("进程扫描完成。");
            }, text => Ui(() => TextProcessStatus.Text = text));
        }

        private void ApplyProcessFilter()
        {
            if (GridProcesses == null) return;
            var query = (TextProcessFilter.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(query))
            {
                GridProcesses.ItemsSource = _processes;
                return;
            }
            GridProcesses.ItemsSource = _processes.Where(x =>
                Contains(x.Name, query) || Contains(x.Company, query)
                || Contains(x.Path, query) || Contains(x.Description, query)).ToList();
        }

        private void TextProcessFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyProcessFilter();
        }

        private void ChkProcessSignature_Changed(object sender, RoutedEventArgs e)
        {
            if (!_shellReady) return;
            _ = LoadProcessesAsync();
        }

        private void BtnProcessRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadProcessesAsync();
        }

        private async void BtnProcessEnd_Click(object sender, RoutedEventArgs e)
        {
            var items = SelectedItems<ProcessItem>(GridProcesses);
            if (items.Count == 0)
            {
                Info("请先选择要结束的进程。");
                return;
            }
            var protectedItems = items.Where(x => x.IsProtected).ToList();
            if (protectedItems.Count == items.Count)
            {
                Info("选中的进程都在保护名单中，不能结束。\n"
                    + string.Join("\n", protectedItems.Select(x => x.Name + "：" + x.ProtectedReason)));
                return;
            }
            if (!Confirm("将结束 " + (items.Count - protectedItems.Count) + " 个进程：\n"
                + string.Join("、", items.Where(x => !x.IsProtected).Select(x => x.Name).Take(10))
                + "\n\n未保存的数据可能丢失。是否继续？"))
            {
                return;
            }
            await RunAsync("正在结束进程...", async token =>
            {
                var errors = new List<string>();
                var ended = 0;
                foreach (var item in items.Where(x => !x.IsProtected))
                {
                    token.ThrowIfCancellationRequested();
                    string error;
                    if (ProcessInventory.EndProcess(item.Id, out error)) ended++;
                    else errors.Add(item.Name + "：" + error);
                }
                var list = await Task.Run(() => ProcessInventory.Scan(false), token);
                _processes = list;
                Ui(() =>
                {
                    ApplyProcessFilter();
                    TextProcessStatus.Text = "已结束 " + ended + " 个进程。"
                        + (errors.Count > 0 ? "失败 " + errors.Count + " 个。" : "");
                    if (errors.Count > 0) Fail("部分进程未能结束：\n" + string.Join("\n", errors.Take(6)));
                });
            });
        }

        private void BtnProcessOpen_Click(object sender, RoutedEventArgs e)
        {
            var item = Selected<ProcessItem>(GridProcesses);
            if (item == null)
            {
                Info("请先选择进程。");
                return;
            }
            if (string.IsNullOrEmpty(item.Path))
            {
                Info("该进程没有可访问的映像路径（可能需要管理员权限）。");
                return;
            }
            RevealPath(item.Path);
        }

        private async Task LoadAppsAsync()
        {
            await RunAsync("正在扫描已安装软件并检查签名...", async token =>
            {
                var list = await Task.Run(() => AppInventory.Scan(true), token);
                _apps = list;
                Ui(() =>
                {
                    ApplyAppFilter();
                    TextAppStatus.Text = "共 " + list.Count + " 个软件。系统组件与受保护项不会被卸载。";
                });
                SetStatus("软件扫描完成。");
            }, text => Ui(() => TextAppStatus.Text = text));
        }

        private void ApplyAppFilter()
        {
            if (GridApps == null) return;
            var query = (TextAppFilter.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(query))
            {
                GridApps.ItemsSource = _apps;
                return;
            }
            GridApps.ItemsSource = _apps.Where(x =>
                Contains(x.Name, query) || Contains(x.Publisher, query)
                || Contains(x.InstallLocation, query)).ToList();
        }

        private void TextAppFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyAppFilter();
        }

        private void BtnAppRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadAppsAsync();
        }

        private void BtnAppUninstall_Click(object sender, RoutedEventArgs e)
        {
            _ = UninstallAppAsync(false);
        }

        private void BtnAppQuietUninstall_Click(object sender, RoutedEventArgs e)
        {
            _ = UninstallAppAsync(true);
        }

        private async Task UninstallAppAsync(bool quiet)
        {
            var app = Selected<InstalledApp>(GridApps);
            if (app == null)
            {
                Info("请先选择软件。");
                return;
            }
            if (app.IsProtected || app.IsSystemComponent)
            {
                Info("该软件被标记为系统组件或受保护项，不能在系统管家里卸载。");
                return;
            }
            if (!Confirm((quiet ? "静默卸载" : "卸载") + "“" + app.Name + "”？\n\n"
                + (quiet ? "将尽量使用软件自带的静默参数，可能没有交互界面。" : "将启动软件自带的卸载程序。")
                + "是否继续？"))
            {
                return;
            }
            await RunAsync("正在启动卸载程序...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = AppInventory.Uninstall(app, quiet, out error);
                    return Tuple.Create(ok, error);
                }, token);
                Ui(() =>
                {
                    if (result.Item1)
                    {
                        TextAppStatus.Text = "已启动“" + app.Name + "”的卸载程序。";
                        Info("卸载程序已启动。请按卸载向导完成操作，之后可刷新列表。");
                    }
                    else
                    {
                        Fail("卸载失败：" + result.Item2);
                    }
                });
            });
        }

        private async Task LoadStoreAppsAsync()
        {
            await RunAsync("正在读取商店应用...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var list = AppInventory.ScanStoreApps(out error);
                    return Tuple.Create(list, error);
                }, token);
                _storeApps = result.Item1;
                Ui(() =>
                {
                    ApplyStoreFilter();
                    TextStoreStatus.Text = "共 " + _storeApps.Count + " 个商店应用。"
                        + (string.IsNullOrEmpty(result.Item2) ? "" : " 读取提示：" + result.Item2);
                });
            }, text => Ui(() => TextStoreStatus.Text = text));
        }

        private void ApplyStoreFilter()
        {
            if (GridStoreApps == null) return;
            var query = (TextStoreFilter.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(query))
            {
                GridStoreApps.ItemsSource = _storeApps;
                return;
            }
            GridStoreApps.ItemsSource = _storeApps.Where(x =>
                Contains(x.Name, query) || Contains(x.Publisher, query)
                || Contains(x.PackageFullName, query)).ToList();
        }

        private void TextStoreFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyStoreFilter();
        }

        private void BtnStoreRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadStoreAppsAsync();
        }

        private async void BtnStoreRemove_Click(object sender, RoutedEventArgs e)
        {
            var app = Selected<AppxPackageItem>(GridStoreApps);
            if (app == null)
            {
                Info("请先选择商店应用。");
                return;
            }
            if (app.IsProtected)
            {
                Info("该应用被标记为受保护，不在这里移除。");
                return;
            }
            if (!Confirm("将移除商店应用“" + app.Name + "”。\n"
                + "这只会移除当前用户的已安装包，不会影响桌面软件。是否继续？"))
            {
                return;
            }
            await RunAsync("正在移除商店应用...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = AppInventory.RemoveStoreApp(app, out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail("移除失败：" + result.Item2));
                    return;
                }
                await LoadStoreAppsCoreAsync(token);
            });
        }

        private async Task LoadStoreAppsCoreAsync(CancellationToken token)
        {
            var result = await Task.Run(() =>
            {
                string error;
                var list = AppInventory.ScanStoreApps(out error);
                return Tuple.Create(list, error);
            }, token);
            _storeApps = result.Item1;
            Ui(() =>
            {
                ApplyStoreFilter();
                TextStoreStatus.Text = "共 " + _storeApps.Count + " 个商店应用。";
            });
        }

        private async Task LoadDriversAsync()
        {
            await RunAsync("正在读取驱动信息...", async token =>
            {
                var list = await Task.Run(() => DriverInventory.Scan(), token);
                _drivers = list;
                Ui(() =>
                {
                    ApplyDriverFilter();
                    TextDriverStatus.Text = "共 " + list.Count + " 个即插即用驱动。";
                });
            }, text => Ui(() => TextDriverStatus.Text = text));
        }

        private void ApplyDriverFilter()
        {
            if (GridDrivers == null) return;
            var query = (TextDriverFilter.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(query))
            {
                GridDrivers.ItemsSource = _drivers;
                return;
            }
            GridDrivers.ItemsSource = _drivers.Where(x =>
                Contains(x.DeviceName, query) || Contains(x.Manufacturer, query)
                || Contains(x.InfName, query) || Contains(x.Signer, query)).ToList();
        }

        private void TextDriverFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyDriverFilter();
        }

        private void BtnDriverRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadDriversAsync();
        }

        #endregion

        #region 计划与更新

        private void EnsureScheduleSection()
        {
            switch (TabSchedule.SelectedIndex)
            {
                case 1:
                    EnsureSection("restore", LoadRestorePointsAsync);
                    break;
                case 2:
                    EnsureSection("hotfixes", LoadHotfixesAsync);
                    break;
                default:
                    EnsureSection("tasks", LoadTasksAsync);
                    break;
            }
        }

        private async Task LoadTasksAsync()
        {
            await RunAsync("正在读取计划任务...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var list = TaskInventory.Scan(out error);
                    return Tuple.Create(list, error);
                }, token);
                _tasks = result.Item1;
                Ui(() =>
                {
                    ApplyTaskFilter();
                    TextTaskStatus.Text = "共 " + _tasks.Count + " 个计划任务。"
                        + (string.IsNullOrEmpty(result.Item2) ? "" : " 读取提示：" + result.Item2);
                });
            }, text => Ui(() => TextTaskStatus.Text = text));
        }

        private void ApplyTaskFilter()
        {
            if (GridTasks == null) return;
            var query = (TextTaskFilter.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(query))
            {
                GridTasks.ItemsSource = _tasks;
                return;
            }
            GridTasks.ItemsSource = _tasks.Where(x =>
                Contains(x.Name, query) || Contains(x.TaskPath, query)
                || Contains(x.Author, query)).ToList();
        }

        private void TextTaskFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyTaskFilter();
        }

        private void BtnTaskRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadTasksAsync();
        }

        private async void BtnTaskEnable_Click(object sender, RoutedEventArgs e)
        {
            await SetTaskEnabledAsync(true);
        }

        private async void BtnTaskDisable_Click(object sender, RoutedEventArgs e)
        {
            await SetTaskEnabledAsync(false);
        }

        private async Task SetTaskEnabledAsync(bool enabled)
        {
            var task = Selected<ScheduledTaskItem>(GridTasks);
            if (task == null)
            {
                Info("请先选择计划任务。");
                return;
            }
            if (!Confirm((enabled ? "启用" : "禁用") + "计划任务“" + task.FullName + "”？"))
            {
                return;
            }
            await RunAsync("正在修改计划任务...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = TaskInventory.SetEnabled(task, enabled, out error);
                    return Tuple.Create(ok, error);
                }, token);
                Ui(() =>
                {
                    if (!result.Item1)
                    {
                        Fail("修改失败：" + result.Item2);
                        return;
                    }
                    GridTasks.Items.Refresh();
                    TextTaskStatus.Text = "任务“" + task.Name + "”已" + (enabled ? "启用" : "禁用") + "。";
                });
            });
        }

        private async void BtnTaskRunInfo_Click(object sender, RoutedEventArgs e)
        {
            var task = Selected<ScheduledTaskItem>(GridTasks);
            if (task == null)
            {
                Info("请先选择计划任务。");
                return;
            }
            await RunAsync("正在读取任务运行信息...", async token =>
            {
                var updated = await Task.Run(() => TaskInventory.LoadRunInfo(task), token);
                Ui(() =>
                {
                    GridTasks.Items.Refresh();
                    TextTaskStatus.Text = "任务“" + task.Name + "”：上次运行 "
                        + (string.IsNullOrEmpty(updated.LastRun) ? "未知" : updated.LastRun)
                        + "，下次运行 " + (string.IsNullOrEmpty(updated.NextRun) ? "未知" : updated.NextRun) + "。";
                });
            });
        }

        private async Task LoadRestorePointsAsync()
        {
            await RunAsync("正在读取系统还原点...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var list = RestorePointInventory.Scan(out error);
                    return Tuple.Create(list, error);
                }, token);
                _restorePoints = result.Item1;
                Ui(() =>
                {
                    GridRestorePoints.ItemsSource = _restorePoints;
                    TextRestoreStatus.Text = _restorePoints.Count == 0
                        ? "没有可用还原点。系统保护可能未开启。"
                        : "共 " + _restorePoints.Count + " 个还原点。"
                          + (string.IsNullOrEmpty(result.Item2) ? "" : " 读取提示：" + result.Item2);
                });
            }, text => Ui(() => TextRestoreStatus.Text = text));
        }

        private void BtnRestoreRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadRestorePointsAsync();
        }

        private async void BtnRestoreCreate_Click(object sender, RoutedEventArgs e)
        {
            var description = (TextRestoreDesc.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(description)) description = "SmartSqlTools 手动还原点";
            if (!Confirm("将创建一个系统还原点：“" + description + "”。\n"
                + "创建还原点需要系统保护已开启，可能需要管理员权限。是否继续？"))
            {
                return;
            }
            await RunAsync("正在创建还原点...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = RestorePointInventory.Create(description, out error);
                    return Tuple.Create(ok, error);
                }, token);
                if (!result.Item1)
                {
                    Ui(() => Fail("创建失败：" + result.Item2));
                    return;
                }
                Ui(() =>
                {
                    TextRestoreStatus.Text = "还原点已创建：" + description;
                    Info("还原点已创建。");
                });
            });
        }

        private async void BtnRestoreApply_Click(object sender, RoutedEventArgs e)
        {
            var point = Selected<RestorePointItem>(GridRestorePoints);
            if (point == null)
            {
                Info("请先选择还原点。");
                return;
            }
            if (!Confirm("将把系统还原到：" + point.TimeText + "（" + point.Description + "）。\n\n"
                + "还原会关闭并重启电脑，未保存的工作会丢失。这是一个影响较大的操作。\n"
                + "确定继续吗？"))
            {
                return;
            }
            if (!Confirm("再次确认：立即启动系统还原并重启？"))
            {
                return;
            }
            await RunAsync("正在启动系统还原...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var ok = RestorePointInventory.Restore(point.SequenceNumber, out error);
                    return Tuple.Create(ok, error);
                }, token);
                Ui(() =>
                {
                    if (result.Item1)
                    {
                        TextRestoreStatus.Text = "系统还原已启动，电脑将很快重启。";
                    }
                    else
                    {
                        Fail("还原失败：" + result.Item2);
                    }
                });
            });
        }

        private async Task LoadHotfixesAsync()
        {
            await RunAsync("正在读取已安装补丁...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var list = UpdateInventory.InstalledHotFixes(out error);
                    return Tuple.Create(list, error);
                }, token);
                Ui(() =>
                {
                    GridHotfixes.ItemsSource = result.Item1;
                    if (GridUpdates.ItemsSource == null)
                    {
                        TextUpdateStatus.Text = "点击“检查更新”读取可用更新。已安装 "
                            + result.Item1.Count + " 个补丁。";
                    }
                });
            }, text => Ui(() => TextUpdateStatus.Text = text));
        }

        private void BtnHotfixRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadHotfixesAsync();
        }

        private async void BtnUpdateSearch_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync("正在检查 Windows 更新，可能需要一段时间...", async token =>
            {
                var result = await Task.Run(() =>
                {
                    string error;
                    var list = UpdateInventory.Search(out error);
                    return Tuple.Create(list, error);
                }, token);
                _updates = result.Item1;
                Ui(() =>
                {
                    GridUpdates.ItemsSource = _updates;
                    TextUpdateStatus.Text = _updates.Count == 0
                        ? "没有可用更新。" + (string.IsNullOrEmpty(result.Item2) ? "" : " " + result.Item2)
                        : "发现 " + _updates.Count + " 个更新，请勾选后安装。"
                          + (string.IsNullOrEmpty(result.Item2) ? "" : " 提示：" + result.Item2);
                });
            }, text => Ui(() => TextUpdateStatus.Text = text));
        }

        private async void BtnUpdateInstall_Click(object sender, RoutedEventArgs e)
        {
            var titles = _updates.Where(x => x.Selected).Select(x => x.Title).Where(x => !string.IsNullOrEmpty(x))
                .ToList();
            if (titles.Count == 0)
            {
                Info("请先勾选要安装的更新。");
                return;
            }
            if (!Confirm("将下载并安装 " + titles.Count + " 个 Windows 更新。\n\n"
                + "安装可能需要较长时间，并可能要求重启。请先保存工作。是否继续？"))
            {
                return;
            }
            await RunAsync("正在安装 Windows 更新...", async token =>
            {
                var result = await Task.Run(() => UpdateInventory.Install(titles, token), token);
                Ui(() =>
                {
                    TextUpdateStatus.Text = result.Success
                        ? "更新安装完成。"
                        : "更新安装未全部完成：" + result.Text;
                    if (!string.IsNullOrEmpty(result.Text))
                    {
                        Info(result.Text);
                    }
                });
                if (result.Success)
                {
                    await LoadHotfixesCoreAsync(token);
                }
            }, text => Ui(() => TextUpdateStatus.Text = text));
        }

        private async Task LoadHotfixesCoreAsync(CancellationToken token)
        {
            var list = await Task.Run(() =>
            {
                string error;
                return UpdateInventory.InstalledHotFixes(out error);
            }, token);
            Ui(() =>
            {
                GridHotfixes.ItemsSource = list;
                TextUpdateStatus.Text = "更新安装完成，已安装补丁 " + list.Count + " 个。";
            });
        }

        #endregion

        private static bool Contains(string source, string query)
        {
            return !string.IsNullOrEmpty(source)
                && source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
