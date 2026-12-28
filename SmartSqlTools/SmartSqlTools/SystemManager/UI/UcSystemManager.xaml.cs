using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SmartSqlTools.SystemManager;
using SmartSqlTools.UserControl;

namespace SmartSqlTools.SystemManager.UI
{
    /// <summary>
    /// 系统管家主界面：左侧分类 + 懒加载页面。
    /// 所有危险动作都在对应页面二次确认；服务层再做一次保护名单/路径校验。
    /// </summary>
    public partial class UcSystemManager : BaseUserControl
    {
        private static readonly string[] PageDescriptions =
        {
            "系统体检 · 综合评分与问题提示",
            "信任中心 · 签名、哈希、清单与更新校验",
            "启动与服务 · 启动项与 Windows 服务",
            "应用与进程 · 进程、软件、商店应用与驱动",
            "计划与更新 · 计划任务、还原点与 Windows 更新",
            "清理与隐私 · 磁盘清理、隐私、浏览器、快捷方式与粉碎",
            "网络工具 · 连通性、Hosts、测速与修复",
            "调优与安全 · 性能、电源、游戏、右键菜单、拦截与 Defender",
            "修复与报告 · SFC/DISM、事件日志、环境变量与报告"
        };

        private readonly HashSet<int> _loadedPages = new HashSet<int>();
        private readonly HashSet<string> _loadedSections = new HashSet<string>();
        private bool _shellReady;
        private bool _activated;
        private bool _busy;
        private CancellationTokenSource _opCts;
        private SystemManagerSettings _settings;
        private HealthSnapshot _health;
        private SelfIntegrityReport _selfReport;
        private UpdateTrustPolicy _policy;

        public UcSystemManager()
        {
            InitializeComponent();
            Loaded += UcSystemManager_Loaded;
            Unloaded += UcSystemManager_Unloaded;
        }

        private void UcSystemManager_Loaded(object sender, RoutedEventArgs e)
        {
            EnsureShellReady();
        }

        private void UcSystemManager_Unloaded(object sender, RoutedEventArgs e)
        {
            try { _opCts?.Cancel(); } catch { }
        }

        private void EnsureShellReady()
        {
            if (_shellReady) return;
            _shellReady = true;
            var admin = IntegrityService.IsAdministrator();
            TextAdmin.Text = admin ? "管理员权限" : "普通权限";
            BadgeAdmin.Background = MakeBrush(admin ? "#e8f6ec" : "#fff3e0");
            TextAdmin.Foreground = MakeBrush(admin ? "#228b54" : "#b46e14");
            _settings = SystemManagerConfigService.Load();

            TabStartup.SelectionChanged += InnerTab_SelectionChanged;
            TabApps.SelectionChanged += InnerTab_SelectionChanged;
            TabSchedule.SelectionChanged += InnerTab_SelectionChanged;
            TabCleanup.SelectionChanged += InnerTab_SelectionChanged;
            TabNetwork.SelectionChanged += InnerTab_SelectionChanged;
            TabTuning.SelectionChanged += InnerTab_SelectionChanged;
            TabRepair.SelectionChanged += InnerTab_SelectionChanged;
        }

        /// <summary>由 MainWindow 在用户打开系统管家时调用，避免启动即扫描。</summary>
        public void EnsureActivated()
        {
            EnsureShellReady();
            _activated = true;
            if (NavList.SelectedIndex < 0)
            {
                NavList.SelectedIndex = 0;
            }
            else
            {
                ShowPage(NavList.SelectedIndex);
            }
        }

        private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_shellReady || !_activated) return;
            if (NavList.SelectedIndex >= 0)
            {
                ShowPage(NavList.SelectedIndex);
            }
        }

        private void ShowPage(int index)
        {
            var pages = new FrameworkElement[]
            {
                PageDashboard, PageTrust, PageStartup, PageApps, PageSchedule,
                PageCleanup, PageNetwork, PageTuning, PageRepair
            };
            if (index < 0 || index >= pages.Length) return;
            for (var i = 0; i < pages.Length; i++)
            {
                pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
            }
            TextHeaderSub.Text = PageDescriptions[index];
            EnsurePageLoaded(index);
            EnsureInnerSelection(index);
        }

        private void EnsurePageLoaded(int index)
        {
            if (!_loadedPages.Add(index)) return;
            switch (index)
            {
                case 0:
                    _ = LoadDashboardAsync();
                    break;
                case 1:
                    _ = LoadTrustAsync();
                    break;
                default:
                    // 其他页面由内部 Tab 懒加载，避免启动时集中扫描。
                    break;
            }
        }

        private void EnsureInnerSelection(int pageIndex)
        {
            switch (pageIndex)
            {
                case 2:
                    EnsureStartupSection();
                    break;
                case 3:
                    EnsureAppsSection();
                    break;
                case 4:
                    EnsureScheduleSection();
                    break;
                case 5:
                    EnsureCleanupSection();
                    break;
                case 6:
                    EnsureNetworkSection();
                    break;
                case 7:
                    EnsureTuningSection();
                    break;
                case 8:
                    EnsureRepairSection();
                    break;
            }
        }

        private void InnerTab_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_activated) return;
            if (ReferenceEquals(sender, TabStartup) && PageStartup.Visibility == Visibility.Visible)
            {
                EnsureStartupSection();
            }
            else if (ReferenceEquals(sender, TabApps) && PageApps.Visibility == Visibility.Visible)
            {
                EnsureAppsSection();
            }
            else if (ReferenceEquals(sender, TabSchedule) && PageSchedule.Visibility == Visibility.Visible)
            {
                EnsureScheduleSection();
            }
            else if (ReferenceEquals(sender, TabCleanup) && PageCleanup.Visibility == Visibility.Visible)
            {
                EnsureCleanupSection();
            }
            else if (ReferenceEquals(sender, TabNetwork) && PageNetwork.Visibility == Visibility.Visible)
            {
                EnsureNetworkSection();
            }
            else if (ReferenceEquals(sender, TabTuning) && PageTuning.Visibility == Visibility.Visible)
            {
                EnsureTuningSection();
            }
            else if (ReferenceEquals(sender, TabRepair) && PageRepair.Visibility == Visibility.Visible)
            {
                EnsureRepairSection();
            }
        }

        #region 通用

        private void SetStatus(string text)
        {
            if (TextSmStatus != null) TextSmStatus.Text = text ?? string.Empty;
        }

        private void Ui(Action action)
        {
            if (action == null) return;
            if (Dispatcher.CheckAccess()) action();
            else Dispatcher.BeginInvoke(action);
        }

        private static SolidColorBrush MakeBrush(string hex)
        {
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
            catch
            {
                return Brushes.Gray;
            }
        }

        private bool Confirm(string message)
        {
            var owner = Window.GetWindow(this);
            return owner != null
                ? MessageBox.Show(owner, message, "系统管家", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) == MessageBoxResult.Yes
                : MessageBox.Show(message, "系统管家", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }

        private void Info(string message)
        {
            var owner = Window.GetWindow(this);
            if (owner != null)
            {
                MessageBox.Show(owner, message, "系统管家", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(message, "系统管家", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void Fail(string message)
        {
            var owner = Window.GetWindow(this);
            if (owner != null)
            {
                MessageBox.Show(owner, message, "系统管家", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(message, "系统管家", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async Task RunAsync(string statusText, Func<CancellationToken, Task> work,
            Action<string> statusSetter = null)
        {
            EnsureShellReady();
            if (_busy)
            {
                SetStatus("已有任务正在执行，请稍候。");
                if (statusSetter != null) statusSetter("已有任务正在执行，请稍候。");
                return;
            }
            _busy = true;
            _opCts = new CancellationTokenSource();
            BtnSmCancel.Visibility = Visibility.Visible;
            BarSmBusy.Visibility = Visibility.Visible;
            SetStatus(statusText);
            if (statusSetter != null) statusSetter(statusText);
            try
            {
                await work(_opCts.Token);
            }
            catch (OperationCanceledException)
            {
                SetStatus("任务已取消。");
                if (statusSetter != null) statusSetter("任务已取消。");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "系统管家操作失败");
                SetStatus("失败：" + ex.Message);
                if (statusSetter != null) statusSetter("失败：" + ex.Message);
            }
            finally
            {
                _busy = false;
                try { _opCts?.Dispose(); } catch { }
                _opCts = null;
                BtnSmCancel.Visibility = Visibility.Collapsed;
                BarSmBusy.Visibility = Visibility.Collapsed;
            }
        }

        private void BtnSmCancel_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_opCts != null)
                {
                    _opCts.Cancel();
                    SetStatus("正在取消...");
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void EnsureSection(string key, Func<Task> loader)
        {
            if (!_loadedSections.Add(key)) return;
            _ = loader();
        }

        private void RevealPath(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                }
                else if (Directory.Exists(path))
                {
                    Process.Start("explorer.exe", "\"" + path + "\"");
                }
                else
                {
                    Info("路径不存在：" + path);
                }
            }
            catch (Exception ex)
            {
                Fail("无法打开位置：" + ex.Message);
            }
        }

        private static T Selected<T>(DataGrid grid) where T : class
        {
            return grid == null ? null : grid.SelectedItem as T;
        }

        private static List<T> SelectedItems<T>(DataGrid grid) where T : class
        {
            if (grid == null) return new List<T>();
            return grid.SelectedItems.OfType<T>().ToList();
        }

        #endregion

        #region 仪表盘

        private void BtnDashScan_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadDashboardAsync();
        }

        private async Task LoadDashboardAsync()
        {
            await RunAsync("正在体检...", async token =>
            {
                Ui(() => TextDashScanned.Text = "正在体检...");
                var snapshot = await SystemHealthService.ScanAsync(token);
                _health = snapshot;
                Ui(() => RenderDashboard(snapshot));
                SetStatus("体检完成。");
            });
        }

        private async Task<HealthSnapshot> ScanHealthAsync(CancellationToken token)
        {
            var snapshot = await SystemHealthService.ScanAsync(token);
            _health = snapshot;
            Ui(() => RenderDashboard(snapshot));
            return snapshot;
        }

        private void RenderDashboard(HealthSnapshot snapshot)
        {
            if (snapshot == null) return;
            TextDashScore.Text = snapshot.Score.ToString();
            TextDashScoreLabel.Text = snapshot.ScoreText;
            var color = snapshot.Score >= 90 ? "#22a06b"
                : snapshot.Score >= 75 ? "#1f6feb"
                : snapshot.Score >= 60 ? "#d98a00"
                : "#d9534f";
            TextDashScore.Foreground = MakeBrush(color);
            BarDashScore.Foreground = MakeBrush(color);
            BarDashScore.Value = snapshot.Score;
            TextDashScanned.Text = "体检时间 " + snapshot.ScannedAt.ToString("yyyy-MM-dd HH:mm:ss")
                + " · " + snapshot.ScoreText;

            TextDashOs.Text = snapshot.OsName;
            TextDashCpu.Text = snapshot.CpuName + " · " + snapshot.CpuText;
            TextDashMemory.Text = snapshot.MemoryText;
            TextDashUptime.Text = snapshot.UptimeText;
            TextDashStartup.Text = snapshot.StartupCount + " 项";
            TextDashServiceProc.Text = snapshot.ServiceCount + " 服务 / " + snapshot.ProcessCount + " 进程";
            TextDashDefender.Text = snapshot.DefenderText;
            TextDashDefender.Foreground = MakeBrush(snapshot.DefenderEnabled ? "#228b54" : "#b46e14");
            if (snapshot.Signature != null)
            {
                TextDashSignature.Text = snapshot.Signature.TrustText + " · " + snapshot.Signature.PublisherText;
                TextDashSignature.Foreground = MakeBrush(SignatureColor(snapshot.Signature.Trust));
            }
            else
            {
                TextDashSignature.Text = "未知";
            }
            var battery = snapshot.Battery;
            TextDashBattery.Text = battery == null
                ? "未知"
                : battery.Present
                    ? battery.ChargePercent + "% · " + battery.Status + " · " + battery.HealthText
                    : battery.HealthText;
            TextDashTempRecycle.Text = snapshot.TempText + " / " + snapshot.RecycleText;
            TextDashReboot.Text = snapshot.PendingReboot ? "是，建议适时重启" : "否";
            TextDashReboot.Foreground = MakeBrush(snapshot.PendingReboot ? "#b46e14" : "#228b54");
            TextDashAdmin.Text = snapshot.IsAdministrator ? "管理员" : "普通用户";

            ListDashDisks.ItemsSource = snapshot.Disks;
            ListDashIssues.ItemsSource = snapshot.Issues;
            TextDashIssuesEmpty.Visibility = snapshot.Issues.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private static string SignatureColor(SignatureTrust trust)
        {
            switch (trust)
            {
                case SignatureTrust.Verified: return "#228b54";
                case SignatureTrust.Unsigned: return "#b46e14";
                case SignatureTrust.Invalid: return "#d9534f";
                default: return "#74818e";
            }
        }

        private void DashIssueAction_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var key = button == null ? null : button.Tag as string;
            switch (key)
            {
                case "cleanup":
                    SelectPage(5);
                    break;
                case "performance":
                    SelectPage(7);
                    TabTuning.SelectedIndex = 0;
                    break;
                case "security":
                    SelectPage(7);
                    TabTuning.SelectedIndex = 4;
                    break;
                case "startup":
                    SelectPage(2);
                    TabStartup.SelectedIndex = 0;
                    break;
                case "reboot":
                    Info("系统正在等待重启。请保存工作，并自行选择合适的重启时间。");
                    break;
                default:
                    Info("该提示没有可直接执行的自动动作，请按描述手动处理。");
                    break;
            }
        }

        private void SelectPage(int index)
        {
            if (NavList.SelectedIndex == index)
            {
                ShowPage(index);
            }
            else
            {
                NavList.SelectedIndex = index;
            }
        }

        private void BtnDashOpenCleanup_Click(object sender, RoutedEventArgs e)
        {
            SelectPage(5);
        }

        private void BtnDashOpenStartup_Click(object sender, RoutedEventArgs e)
        {
            SelectPage(2);
        }

        private void BtnDashOpenTrust_Click(object sender, RoutedEventArgs e)
        {
            SelectPage(1);
        }

        private async void BtnDashTune_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("将执行以下安全优化：\n\n"
                + "· 清理 24 小时前的安全级临时文件（移到回收站）\n"
                + "· 刷新 DNS 缓存\n\n"
                + "不会删除文档、图片或个人文件。是否继续？"))
            {
                return;
            }
            _settings = SystemManagerConfigService.Load();
            await RunAsync("正在一键优化...", async token =>
            {
                var settings = _settings;
                var result = await Task.Run(() => SystemHealthService.QuickTuneUp(settings, token), token);
                Ui(() => Info(result.Summary));
                await ScanHealthAsync(token);
                SetStatus("一键优化完成。");
            });
        }

        private async void BtnDashReport_Click(object sender, RoutedEventArgs e)
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var dialog = new SaveFileDialog
            {
                Title = "保存系统报告",
                Filter = "HTML 报告|*.html",
                FileName = "SmartSqlTools-系统报告-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".html",
                InitialDirectory = Directory.Exists(desktop)
                    ? desktop
                    : AppDomain.CurrentDomain.BaseDirectory
            };
            if (dialog.ShowDialog() != true) return;
            var path = dialog.FileName;
            await RunAsync("正在生成系统报告...", async token =>
            {
                await Task.Run(() =>
                {
                    string error;
                    if (!SystemReportService.SaveReport(path, true, out error))
                    {
                        throw new InvalidOperationException(error);
                    }
                }, token);
                Ui(() =>
                {
                    SetStatus("报告已保存：" + path);
                    Info("系统报告已保存：\n" + path);
                });
            });
        }

        #endregion

        #region 信任中心

        private void BtnTrustRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadTrustAsync();
        }

        private async Task LoadTrustAsync()
        {
            await RunAsync("正在检查程序完整性与签名...", async token =>
            {
                var result = await Task.Run(() => System.Tuple.Create(
                    IntegrityService.InspectSelf(),
                    IntegrityService.LoadPolicy()), token);
                _selfReport = result.Item1;
                _policy = result.Item2;
                Ui(RenderTrust);
                SetStatus("完整性检查完成。");
            });
        }

        private void RenderTrust()
        {
            var report = _selfReport;
            if (report == null) return;
            TextTrustExe.Text = report.ExePath;
            TextTrustVersion.Text = (string.IsNullOrEmpty(report.FileVersion) ? "未知版本" : report.FileVersion)
                + (string.IsNullOrEmpty(report.Company) ? "" : " · " + report.Company);
            TextTrustSize.Text = SystemManagerFormat.Bytes(report.Size);
            TextTrustHash.Text = string.IsNullOrEmpty(report.Sha256) ? "无法计算" : report.Sha256;
            var signature = report.Signature;
            if (signature == null)
            {
                TextTrustSig.Text = "未知";
                TextTrustPublisher.Text = "—";
                TextTrustIssuer.Text = "—";
                TextTrustThumb.Text = "—";
                TextTrustExpiry.Text = "—";
                TextTrustDetail.Text = "没有签名报告。";
            }
            else
            {
                TextTrustSig.Text = signature.TrustText + " · " + signature.PublisherText
                    + "（Windows: " + signature.WindowsResult + "）";
                TextTrustSig.Foreground = MakeBrush(SignatureColor(signature.Trust));
                TextTrustPublisher.Text = signature.PublisherText;
                TextTrustIssuer.Text = string.IsNullOrEmpty(signature.Issuer) ? "—" : signature.Issuer;
                TextTrustThumb.Text = string.IsNullOrEmpty(signature.Thumbprint) ? "—" : signature.Thumbprint;
                TextTrustExpiry.Text = signature.NotBefore.HasValue && signature.NotAfter.HasValue
                    ? signature.NotBefore.Value.ToString("yyyy-MM-dd") + " 至 "
                      + signature.NotAfter.Value.ToString("yyyy-MM-dd")
                    : "无证书信息";
                TextTrustDetail.Text = signature.Detail;
            }
            TextTrustManifest.Text = report.ManifestStatus;
            TextTrustChecked.Text = report.CheckedAt.ToString("yyyy-MM-dd HH:mm:ss")
                + (report.IsAdministrator ? " · 管理员" : " · 普通用户");

            var policy = _policy ?? new UpdateTrustPolicy();
            TextPolicyPublisher.Text = policy.ExpectedPublisher ?? string.Empty;
            TextPolicyThumbprint.Text = policy.ExpectedThumbprint ?? string.Empty;
            TextPolicySha.Text = policy.ExpectedSha256 ?? string.Empty;
            ChkPolicyRequireSig.IsChecked = policy.RequireSignature;
            ChkPolicyAllowUnsigned.IsChecked = policy.AllowUnsignedWithHash;
            TextTrustPolicyStatus.Text = "策略文件：" + IntegrityService.TrustPolicyPath
                + (File.Exists(IntegrityService.TrustPolicyPath) ? "" : "（尚未创建）");
        }

        private void BtnTrustCopyHash_Click(object sender, RoutedEventArgs e)
        {
            if (_selfReport == null || string.IsNullOrEmpty(_selfReport.Sha256))
            {
                Info("尚未计算出哈希，请先点击“重新检查”。");
                return;
            }
            try
            {
                Clipboard.SetText(_selfReport.Sha256);
                SetStatus("SHA-256 已复制到剪贴板。");
            }
            catch (Exception ex)
            {
                Fail("复制失败：" + ex.Message);
            }
        }

        private async void BtnTrustSidecar_Click(object sender, RoutedEventArgs e)
        {
            if (_selfReport == null) return;
            if (!Confirm("将在程序目录写入 .sha256 侧车文件，用于发布时核对。\n"
                + "如果程序安装在 Program Files，可能需要管理员权限。是否继续？"))
            {
                return;
            }
            var exe = _selfReport.ExePath;
            await RunAsync("正在写入校验文件...", async token =>
            {
                var path = await Task.Run(() => IntegrityService.WriteSha256Sidecar(exe), token);
                Ui(() =>
                {
                    SetStatus("已写入：" + path);
                    Info("校验文件已写入：\n" + path);
                });
            });
        }

        private async void BtnTrustManifestSave_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("将为程序目录生成完整性清单（SystemManagerIntegrity.json）。\n"
                + "生成过程会读取目录内的可执行文件和配置文件并计算 SHA-256，可能需要一会儿。是否继续？"))
            {
                return;
            }
            var folder = AppDomain.CurrentDomain.BaseDirectory;
            await RunAsync("正在生成完整性清单...", async token =>
            {
                var path = await Task.Run(() => IntegrityService.SaveManifest(folder), token);
                Ui(() =>
                {
                    SetStatus("完整性清单已生成：" + path);
                    Info("完整性清单已生成：\n" + path);
                    _ = LoadTrustAsync();
                });
            });
        }

        private async void BtnTrustManifestVerify_Click(object sender, RoutedEventArgs e)
        {
            var folder = AppDomain.CurrentDomain.BaseDirectory;
            var manifest = IntegrityService.ManifestPath(folder);
            if (!File.Exists(manifest))
            {
                Info("未找到完整性清单，请先点击“生成完整性清单”。");
                return;
            }
            await RunAsync("正在校验完整性清单...", async token =>
            {
                var diff = await Task.Run(() => IntegrityService.VerifyManifest(folder, manifest), token);
                Ui(() =>
                {
                    var text = diff.Summary;
                    if (diff.Missing.Count > 0)
                    {
                        text += "\n缺失：" + string.Join("、", diff.Missing.Take(8))
                            + (diff.Missing.Count > 8 ? " 等" : "");
                    }
                    if (diff.Changed.Count > 0)
                    {
                        text += "\n变化：" + string.Join("、", diff.Changed.Take(8))
                            + (diff.Changed.Count > 8 ? " 等" : "");
                    }
                    if (diff.Extra.Count > 0)
                    {
                        text += "\n新增：" + string.Join("、", diff.Extra.Take(8))
                            + (diff.Extra.Count > 8 ? " 等" : "");
                    }
                    TextTrustManifest.Text = text;
                    TextTrustVerifyResult.Text = diff.IsMatch ? "清单一致。" : "清单不一致，请确认文件是否被替换或升级。";
                    TextTrustVerifyResult.Foreground = MakeBrush(diff.IsMatch ? "#228b54" : "#d9534f");
                    SetStatus(diff.IsMatch ? "清单一致。" : "清单不一致。");
                });
            });
        }

        private void BtnTrustOpenData_Click(object sender, RoutedEventArgs e)
        {
            RevealPath(IntegrityService.DataDirectory);
        }

        private UpdateTrustPolicy BuildPolicy()
        {
            return new UpdateTrustPolicy
            {
                ExpectedPublisher = TextPolicyPublisher.Text.Trim(),
                ExpectedThumbprint = TextPolicyThumbprint.Text.Trim(),
                ExpectedSha256 = TextPolicySha.Text.Trim(),
                RequireSignature = ChkPolicyRequireSig.IsChecked == true,
                AllowUnsignedWithHash = ChkPolicyAllowUnsigned.IsChecked == true
            };
        }

        private void BtnTrustSavePolicy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _policy = BuildPolicy();
                IntegrityService.SavePolicy(_policy);
                TextTrustPolicyStatus.Text = "策略已保存：" + IntegrityService.TrustPolicyPath;
                SetStatus("校验策略已保存。");
            }
            catch (Exception ex)
            {
                Fail("保存策略失败：" + ex.Message);
            }
        }

        private async void BtnTrustVerifyFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要按策略校验的文件",
                Filter = "所有文件|*.*"
            };
            if (dialog.ShowDialog() != true) return;
            var file = dialog.FileName;
            var policy = BuildPolicy();
            await RunAsync("正在校验文件...", async token =>
            {
                var result = await Task.Run(() => IntegrityService.VerifyUpdate(file, policy), token);
                Ui(() =>
                {
                    var signature = result.Signature;
                    TextTrustVerifyResult.Text = (result.Accepted ? "接受：" : "拒绝：") + result.Reason
                        + "\nSHA-256：" + (result.Sha256 ?? "—")
                        + (signature == null ? "" : "\n签名：" + signature.TrustText + " · " + signature.PublisherText);
                    TextTrustVerifyResult.Foreground = MakeBrush(result.Accepted ? "#228b54" : "#d9534f");
                    SetStatus(result.Accepted ? "校验通过。" : "校验未通过。");
                });
            });
        }

        private void BtnTrustSignScript_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm("将生成一个 PowerShell 自签名脚本，但不会自动执行，也不会自动安装证书。\n"
                + "自签名只适合内部测试，陌生电脑不会自动信任。是否继续？"))
            {
                return;
            }
            try
            {
                var exe = _selfReport != null && !string.IsNullOrEmpty(_selfReport.ExePath)
                    ? _selfReport.ExePath
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SmartSqlTools.exe");
                var path = IntegrityService.WriteCodeSigningScript(exe);
                TextTrustSignStatus.Text = "脚本已写入：" + path + "（请自行审阅后再以管理员身份运行）";
                SetStatus("自签名脚本已生成。");
                RevealPath(path);
            }
            catch (Exception ex)
            {
                Fail("生成脚本失败：" + ex.Message);
            }
        }

        #endregion
    }
}
