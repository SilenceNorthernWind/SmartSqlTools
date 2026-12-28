using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using SmartSqlTools.DocUtils.DBDoc;
using SmartSqlTools.Framework;
using SmartSqlTools.Framework.SqliteModel;
using SmartSqlTools.Helper;
using SmartSqlTools.Tools3000;
using SmartSqlTools.Tools3000.Capture;
using SmartSqlTools.Tools3000.Download;
using SmartSqlTools.Tools3000.Download.BitTorrent;
using SmartSqlTools.Tools3000.Remote;
using SmartSqlTools.Tools3000.Search;
using SmartSqlTools.Views;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;
using ZXing.Rendering;

namespace SmartSqlTools.UserControl
{
    /// <summary>
    /// Tools3000 本地助手：剪贴板历史、文件/截图索引、全局热键、输入监听与导出。
    /// </summary>
    public partial class UcTools3000 : BaseUserControl
    {
        private Tools3000Config _config;
        private SQLiteHelper _helper;
        private readonly ClipboardWatcher _clipboardWatcher = new ClipboardWatcher();
        private readonly GlobalHotkeyManager _hotkeyManager = new GlobalHotkeyManager();
        private readonly KeyboardHookMonitor _keyboardHook = new KeyboardHookMonitor();
        private readonly MouseGestureMonitor _gestureMonitor = new MouseGestureMonitor();
        private readonly ObservableCollection<KeyCapturedEventArgs> _inputRows = new ObservableCollection<KeyCapturedEventArgs>();
        private GestureActionExecutor _gestureExecutor;
        private LanTransferServer _transferServer;
        private LauncherWindow _launcher;
        private List<ClipboardItem> _clipboardItems = new List<ClipboardItem>();
        private List<ToolsIndexItem> _fileItems = new List<ToolsIndexItem>();
        private List<ToolsIndexItem> _shotItems = new List<ToolsIndexItem>();
        private readonly ObservableCollection<DownloadTask> _downloadTasks = new ObservableCollection<DownloadTask>();
        private readonly Dictionary<string, DownloadEngine> _downloadEngines = new Dictionary<string, DownloadEngine>();
        private RemoteHostServer _remoteHost;
        private RemoteViewerWindow _remoteViewer;
        private bool _downloadLoaded;
        private string _lastCapturedDownloadUrl;
        private CancellationTokenSource _indexCts;
        private int _fileIndexTotal;
        private bool _loaded;
        private bool _suppressConfigEvents;

        public UcTools3000()
        {
            InitializeComponent();
            DataContext = this;
            GridInput.ItemsSource = _inputRows;
            GridDownloads.ItemsSource = _downloadTasks;
            Loaded += UcTools3000_Loaded;
            Unloaded += UcTools3000_Unloaded;
        }

        public bool IsInitialized => _loaded;

        /// <summary>
        /// 页面被收在隐藏面板中时 Loaded 可能延后，主窗口加载完成后主动初始化一次，
        /// 保证全局热键和剪贴板监听在未打开页面时也能工作。
        /// </summary>
        public void EnsureInitialized()
        {
            if (_loaded)
            {
                return;
            }
            UcTools3000_Loaded(this, new RoutedEventArgs());
        }

        private void UcTools3000_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loaded)
            {
                return;
            }
            _loaded = true;

            _config = Tools3000ConfigService.Load();
            _helper = SQLiteHelper.GetInstance();
            ToolsContentIndexer.EnsureSchema(_helper);
            _gestureExecutor = new GestureActionExecutor(HandleModuleAction);
            BindConfigToUi();
            BindDownloadUi();
            BindRemoteUi();

            var window = Window.GetWindow(this);
            if (!(window is ToolBox))
            {
                // 作为左侧导航页面使用时不需要“返回”工具箱
                BtnReturn.Visibility = Visibility.Collapsed;
            }
            _clipboardWatcher.Captured += ClipboardWatcher_Captured;
            _clipboardWatcher.Attach(window);
            _hotkeyManager.HotkeyPressed += HotkeyManager_HotkeyPressed;
            _hotkeyManager.Attach(window);
            _keyboardHook.KeyCaptured += KeyboardHook_KeyCaptured;
            _gestureMonitor.GestureDetected += GestureMonitor_GestureDetected;

            RegisterHotkeys();

            _suppressConfigEvents = true;
            ChkClipMonitor.IsChecked = _config.IsModuleEnabled(Tools3000ConfigService.ClipboardModule);
            _suppressConfigEvents = false;
            if (ChkClipMonitor.IsChecked == true || (_config != null && _config.DownloadClipboardCapture))
            {
                StartClipboardMonitoring();
            }
            else
            {
                TextClipStatus.Text = "监听已关闭";
            }

            UpdateGestureState();
            UpdateTransferState();

            RefreshClipboard();
            RefreshIndex("File");
            RefreshIndex("Screenshot");
            UpdateStartupStatus();
            UpdateIndexSettingsSummary();
            ScheduleAutoIndex();
        }

        /// <summary>
        /// 参考 Everything 的后台更新：距离上次索引超过配置间隔时，在后台静默更新。
        /// </summary>
        private void ScheduleAutoIndex()
        {
            if (_config == null || !ToolsIndexService.NeedsAutoRefresh(_config))
            {
                return;
            }
            if (_config.IndexAllDrives && _config.UseMft && !StartupManager.IsElevated)
            {
                SetIndexStatus("File", "全盘索引需要管理员权限，已跳过自动更新；可手动建立索引或重启为管理员。");
                return;
            }
            Dispatcher.BeginInvoke(new Action(RunAutoIndex), DispatcherPriority.Background);
        }

        private async void RunAutoIndex()
        {
            try
            {
                await RunIndexAsync("File", _config.FileIndexRoot, true);
            }
            catch (Exception ex)
            {
                SetIndexStatus("File", "自动索引失败：" + ex.Message);
            }
        }

        private void UcTools3000_Unloaded(object sender, RoutedEventArgs e)
        {
            StopIndex();
            _keyboardHook.Stop();
            _gestureMonitor.Dispose();
            _gestureMonitor.GestureDetected -= GestureMonitor_GestureDetected;
            _transferServer?.Dispose();
            _transferServer = null;
            _launcher?.Close();
            _launcher = null;
            try
            {
                _remoteHost?.Dispose();
            }
            catch
            {
            }
            _remoteHost = null;
            _remoteViewer?.Close();
            _remoteViewer = null;
            foreach (var engine in _downloadEngines.Values.ToList())
            {
                engine.Cancel();
            }
            _downloadEngines.Clear();
            _clipboardWatcher.Dispose();
            _hotkeyManager.Dispose();
            _loaded = false;
        }

        private void BtnReturn_Click(object sender, RoutedEventArgs e)
        {
            var parentWindow = Window.GetWindow(this);
            if (parentWindow is ToolBox toolBox)
            {
                toolBox.UcBox.Content = new UcMainTools();
                return;
            }
            if (parentWindow is MainWindow mainWindow)
            {
                mainWindow.ShowManagerView();
            }
        }

        #region 配置

        private void HotkeyBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox box)
            {
                var current = string.IsNullOrWhiteSpace(box.Text) ? "未设置" : box.Text;
                TextHotkeyStatus.Text = $"请直接按下组合键（当前：{current}）";
            }
        }

        private void HotkeyBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
        }

        private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!(sender is TextBox box))
            {
                return;
            }

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab)
            {
                return;
            }
            if (key == Key.Escape || key == Key.Back || key == Key.Delete)
            {
                box.Text = string.Empty;
                e.Handled = true;
                ApplyHotkey(box, string.Empty);
                return;
            }
            if (IsModifierKey(key) || key == Key.None)
            {
                // 只按下修饰键时继续等待主键
                e.Handled = true;
                return;
            }

            var modifiers = Keyboard.Modifiers;
            if (modifiers == ModifierKeys.None)
            {
                TextHotkeyStatus.Text = "全局热键必须包含 Ctrl / Alt / Shift 中至少一个修饰键";
                e.Handled = true;
                return;
            }
            if (modifiers.HasFlag(ModifierKeys.Windows))
            {
                TextHotkeyStatus.Text = "Win 组合键通常被系统占用，请改用 Ctrl / Alt / Shift";
                e.Handled = true;
                return;
            }

            if (!TryFormatHotkey(modifiers, key, out var gesture, out var error))
            {
                TextHotkeyStatus.Text = error;
                e.Handled = true;
                return;
            }

            box.Text = gesture;
            e.Handled = true;
            ApplyHotkey(box, gesture);
        }

        private static bool IsModifierKey(Key key)
        {
            switch (key)
            {
                case Key.LeftCtrl:
                case Key.RightCtrl:
                case Key.LeftAlt:
                case Key.RightAlt:
                case Key.LeftShift:
                case Key.RightShift:
                case Key.LWin:
                case Key.RWin:
                case Key.System:
                    return true;
                default:
                    return false;
            }
        }

        private static bool TryFormatHotkey(ModifierKeys modifiers, Key key, out string gesture, out string error)
        {
            gesture = null;
            error = null;

            string name;
            if (key >= Key.A && key <= Key.Z)
            {
                name = key.ToString();
            }
            else if (key >= Key.D0 && key <= Key.D9)
            {
                name = ((char)('0' + ((int)key - (int)Key.D0))).ToString();
            }
            else if (key >= Key.NumPad0 && key <= Key.NumPad9)
            {
                name = key.ToString();
            }
            else if (key >= Key.F1 && key <= Key.F24)
            {
                name = key.ToString();
            }
            else
            {
                switch (key)
                {
                    case Key.Space:
                        name = "Space";
                        break;
                    case Key.Enter:
                        name = "Enter";
                        break;
                    case Key.Insert:
                        name = "Insert";
                        break;
                    case Key.Home:
                        name = "Home";
                        break;
                    case Key.End:
                        name = "End";
                        break;
                    case Key.PageUp:
                        name = "PageUp";
                        break;
                    case Key.PageDown:
                        name = "PageDown";
                        break;
                    case Key.Up:
                        name = "Up";
                        break;
                    case Key.Down:
                        name = "Down";
                        break;
                    case Key.Left:
                        name = "Left";
                        break;
                    case Key.Right:
                        name = "Right";
                        break;
                    default:
                        error = "不支持该按键，请使用字母、数字、F1-F24 或方向键";
                        return false;
                }
            }

            var parts = new List<string>();
            if (modifiers.HasFlag(ModifierKeys.Control))
            {
                parts.Add("Ctrl");
            }
            if (modifiers.HasFlag(ModifierKeys.Alt))
            {
                parts.Add("Alt");
            }
            if (modifiers.HasFlag(ModifierKeys.Shift))
            {
                parts.Add("Shift");
            }
            parts.Add(name);
            gesture = string.Join("+", parts);
            return true;
        }

        private void ApplyHotkey(TextBox box, string gesture)
        {
            if (_config == null)
            {
                return;
            }
            var module = GetHotkeyModule(box);
            if (module == null)
            {
                return;
            }

            UpdateModule(module, _config.IsModuleEnabled(module), gesture);
            Tools3000ConfigService.Save(_config);
            RegisterHotkeys();
            if (!string.IsNullOrWhiteSpace(gesture) && TextHotkeyStatus.Text == "全局热键已注册")
            {
                TextHotkeyStatus.Text = $"已应用：{box.Name} = {gesture}";
            }
        }

        private string GetHotkeyModule(TextBox box)
        {
            if (ReferenceEquals(box, TextHotkeyClip))
            {
                return Tools3000ConfigService.ClipboardModule;
            }
            if (ReferenceEquals(box, TextHotkeyFile))
            {
                return Tools3000ConfigService.FileIndexModule;
            }
            if (ReferenceEquals(box, TextHotkeyShot))
            {
                return Tools3000ConfigService.ScreenshotModule;
            }
            if (ReferenceEquals(box, TextHotkeyInput))
            {
                return Tools3000ConfigService.InputMonitorModule;
            }
            if (ReferenceEquals(box, TextHotkeyLauncher))
            {
                return Tools3000ConfigService.LauncherModule;
            }
            if (ReferenceEquals(box, TextHotkeyCapture))
            {
                return Tools3000ConfigService.CaptureModule;
            }
            if (ReferenceEquals(box, TextHotkeyGesture))
            {
                return Tools3000ConfigService.GestureModule;
            }
            if (ReferenceEquals(box, TextHotkeyTransfer))
            {
                return Tools3000ConfigService.TransferModule;
            }
            return null;
        }

        private void BindConfigToUi()
        {
            _suppressConfigEvents = true;
            try
            {
                TextFileRoot.Text = Tools3000ConfigService.ExpandPath(_config.FileIndexRoot);
                TextShotRoot.Text = Tools3000ConfigService.ExpandPath(_config.ScreenshotRoot);
                TextCfgFileRoot.Text = _config.FileIndexRoot;
                TextCfgShotRoot.Text = _config.ScreenshotRoot;
                TextMaxClip.Text = _config.MaxClipboardItems.ToString();
                TextDbPath.Text = Tools3000ConfigService.ExpandPath(_config.LocalDbPath);
                TextConfigPath.Text = $"配置文件：{Tools3000ConfigService.ConfigPath}";
                ChkMft.IsChecked = _config.UseMft;
                ChkIndexAllDrives.IsChecked = _config.IndexAllDrives;
                ChkAutoIndex.IsChecked = _config.AutoIndexOnStartup;
                TextAutoIndexHours.Text = _config.AutoIndexHours.ToString();
                ChkStartWithWindows.IsChecked = _config.StartWithWindows;
                ChkStartMinimized.IsChecked = _config.StartMinimized;
                ChkMinimizeToTray.IsChecked = _config.MinimizeToTray;
                ChkCloseToTray.IsChecked = _config.CloseToTray;
                ChkShowTrayIcon.IsChecked = _config.ShowTrayIcon;
                ChkCfgShellIntegration.IsChecked = _config.ShellIntegrationEnabled;
                ChkCfgShellPreview.IsChecked = _config.ShellPreviewVerbEnabled;

                ChkCfgContentIndex.IsChecked = _config.ContentIndexEnabled;
                ChkContentIndex.IsChecked = _config.ContentIndexEnabled;
                TextContentMaxFiles.Text = _config.ContentIndexMaxFiles.ToString();
                TextContentMaxKb.Text = _config.ContentMaxFileKb.ToString();
                TextGifFps.Text = _config.GifFps.ToString();
                TextGifSeconds.Text = _config.GifMaxSeconds.ToString();
                TextTransferPort.Text = _config.TransferPort.ToString();
                TextTransferFolder.Text = _config.TransferFolder;

                var clip = _config.GetModule(Tools3000ConfigService.ClipboardModule);
                ChkModClip.IsChecked = clip?.Enabled ?? false;
                TextHotkeyClip.Text = clip?.Hotkey ?? string.Empty;

                var file = _config.GetModule(Tools3000ConfigService.FileIndexModule);
                ChkModFile.IsChecked = file?.Enabled ?? false;
                TextHotkeyFile.Text = file?.Hotkey ?? string.Empty;

                var shot = _config.GetModule(Tools3000ConfigService.ScreenshotModule);
                ChkModShot.IsChecked = shot?.Enabled ?? false;
                TextHotkeyShot.Text = shot?.Hotkey ?? string.Empty;

                var input = _config.GetModule(Tools3000ConfigService.InputMonitorModule);
                ChkModInput.IsChecked = input?.Enabled ?? false;
                TextHotkeyInput.Text = input?.Hotkey ?? string.Empty;

                var launcher = _config.GetModule(Tools3000ConfigService.LauncherModule);
                ChkModLauncher.IsChecked = launcher?.Enabled ?? false;
                TextHotkeyLauncher.Text = launcher?.Hotkey ?? string.Empty;

                foreach (ComboBoxItem item in CboLauncherTheme.Items)
                {
                    if (string.Equals((string)item.Tag, _config.LauncherTheme, StringComparison.OrdinalIgnoreCase))
                    {
                        CboLauncherTheme.SelectedItem = item;
                        break;
                    }
                }
                if (CboLauncherTheme.SelectedItem == null && CboLauncherTheme.Items.Count > 0)
                {
                    CboLauncherTheme.SelectedIndex = 0;
                }

                var capture = _config.GetModule(Tools3000ConfigService.CaptureModule);
                ChkModCapture.IsChecked = capture?.Enabled ?? false;
                TextHotkeyCapture.Text = capture?.Hotkey ?? string.Empty;

                var gesture = _config.GetModule(Tools3000ConfigService.GestureModule);
                ChkModGesture.IsChecked = gesture?.Enabled ?? false;
                ChkGestureEnabled.IsChecked = gesture?.Enabled ?? false;
                TextHotkeyGesture.Text = gesture?.Hotkey ?? string.Empty;

                var transfer = _config.GetModule(Tools3000ConfigService.TransferModule);
                ChkModTransfer.IsChecked = transfer?.Enabled ?? false;
                ChkTransferEnabled.IsChecked = transfer?.Enabled ?? false;
                TextHotkeyTransfer.Text = transfer?.Hotkey ?? string.Empty;
            }
            finally
            {
                _suppressConfigEvents = false;
            }
        }

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            _config.FileIndexRoot = TextCfgFileRoot.Text.Trim();
            _config.ScreenshotRoot = TextCfgShotRoot.Text.Trim();
            _config.UseMft = ChkMft.IsChecked == true;
            if (int.TryParse(TextMaxClip.Text.Trim(), out var max) && max >= 20)
            {
                _config.MaxClipboardItems = max;
            }
            _config.ContentIndexEnabled = ChkCfgContentIndex.IsChecked == true;
            if (int.TryParse(TextContentMaxFiles.Text.Trim(), out var maxFiles) && maxFiles >= 100)
            {
                _config.ContentIndexMaxFiles = maxFiles;
            }
            if (int.TryParse(TextContentMaxKb.Text.Trim(), out var maxKb) && maxKb >= 16)
            {
                _config.ContentMaxFileKb = maxKb;
            }
            if (int.TryParse(TextGifFps.Text.Trim(), out var fps) && fps >= 2 && fps <= 30)
            {
                _config.GifFps = fps;
            }
            if (int.TryParse(TextGifSeconds.Text.Trim(), out var seconds) && seconds >= 1)
            {
                _config.GifMaxSeconds = seconds;
            }
            if (int.TryParse(TextTransferPort.Text.Trim(), out var port) && port >= 1024 && port <= 65535)
            {
                _config.TransferPort = port;
            }
            _config.TransferFolder = TextTransferFolder.Text.Trim();
            if (!string.IsNullOrWhiteSpace((TextDownloadFolder.Text ?? string.Empty).Trim()))
            {
                _config.DownloadFolder = TextDownloadFolder.Text.Trim();
            }
            if (int.TryParse((TextRemotePort.Text ?? string.Empty).Trim(), out var remotePort) &&
                remotePort >= 1024 && remotePort <= 65535)
            {
                _config.RemotePort = remotePort;
            }
            if (int.TryParse((TextRemoteDiscoveryPort.Text ?? string.Empty).Trim(), out var discoveryPort) &&
                discoveryPort >= 1024 && discoveryPort <= 65535)
            {
                _config.RemoteDiscoveryPort = discoveryPort;
            }
            if (!string.IsNullOrWhiteSpace((TextRemotePsk.Text ?? string.Empty).Trim()))
            {
                _config.RemotePsk = TextRemotePsk.Text.Trim();
            }

            UpdateModule(Tools3000ConfigService.ClipboardModule, ChkModClip.IsChecked == true, TextHotkeyClip.Text);
            UpdateModule(Tools3000ConfigService.FileIndexModule, ChkModFile.IsChecked == true, TextHotkeyFile.Text);
            UpdateModule(Tools3000ConfigService.ScreenshotModule, ChkModShot.IsChecked == true, TextHotkeyShot.Text);
            UpdateModule(Tools3000ConfigService.InputMonitorModule, ChkModInput.IsChecked == true, TextHotkeyInput.Text);
            UpdateModule(Tools3000ConfigService.LauncherModule, ChkModLauncher.IsChecked == true, TextHotkeyLauncher.Text);
            UpdateModule(Tools3000ConfigService.CaptureModule, ChkModCapture.IsChecked == true, TextHotkeyCapture.Text);
            UpdateModule(Tools3000ConfigService.GestureModule, ChkModGesture.IsChecked == true, TextHotkeyGesture.Text);
            UpdateModule(Tools3000ConfigService.TransferModule, ChkModTransfer.IsChecked == true, TextHotkeyTransfer.Text);

            _config.IndexAllDrives = ChkIndexAllDrives.IsChecked == true;
            _config.AutoIndexOnStartup = ChkAutoIndex.IsChecked == true;
            if (int.TryParse(TextAutoIndexHours.Text.Trim(), out var autoHours) && autoHours >= 1)
            {
                _config.AutoIndexHours = autoHours;
            }
            _config.StartWithWindows = ChkStartWithWindows.IsChecked == true;
            _config.StartMinimized = ChkStartMinimized.IsChecked == true;
            _config.MinimizeToTray = ChkMinimizeToTray.IsChecked == true;
            _config.CloseToTray = ChkCloseToTray.IsChecked == true;
            _config.ShowTrayIcon = ChkShowTrayIcon.IsChecked == true;
            _config.ShellIntegrationEnabled = ChkCfgShellIntegration.IsChecked == true;
            _config.ShellPreviewVerbEnabled = ChkCfgShellPreview.IsChecked == true;

            if (_config.StartWithWindows != StartupManager.IsEnabled)
            {
                if (!StartupManager.SetEnabled(_config.StartWithWindows))
                {
                    _config.StartWithWindows = StartupManager.IsEnabled;
                    _suppressConfigEvents = true;
                    ChkStartWithWindows.IsChecked = _config.StartWithWindows;
                    _suppressConfigEvents = false;
                    Oops.God("写入开机启动项失败，请检查安全软件或权限设置");
                }
            }

            Tools3000ConfigService.Save(_config);
            try
            {
                ShellIntegrationService.Apply(_config.ShellIntegrationEnabled, _config.ShellPreviewVerbEnabled);
            }
            catch (Exception ex)
            {
                Oops.God("写入资源管理器右键菜单失败：" + ex.Message);
            }
            TextFileRoot.Text = Tools3000ConfigService.ExpandPath(_config.FileIndexRoot);
            TextShotRoot.Text = Tools3000ConfigService.ExpandPath(_config.ScreenshotRoot);
            TextDbPath.Text = Tools3000ConfigService.ExpandPath(_config.LocalDbPath);

            RegisterHotkeys();
            UpdateClipboardModuleState();
            UpdateGestureState();
            StopTransferServer(true);
            UpdateTransferState();
            UpdateStartupStatus();
            UpdateIndexSettingsSummary();
            (Window.GetWindow(this) as MainWindow)?.ApplyToolsSettings();
            Oops.Success("配置已保存");
        }

        /// <summary>
        /// 启动/托盘开关即时生效（参考 Flow Launcher 的设置行为）。
        /// </summary>
        private void ToolsBehavior_Changed(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents || _config == null)
            {
                return;
            }

            _config.StartMinimized = ChkStartMinimized.IsChecked == true;
            _config.MinimizeToTray = ChkMinimizeToTray.IsChecked == true;
            _config.CloseToTray = ChkCloseToTray.IsChecked == true;
            _config.ShowTrayIcon = ChkShowTrayIcon.IsChecked == true;

            var startWithWindows = ChkStartWithWindows.IsChecked == true;
            if (startWithWindows != StartupManager.IsEnabled)
            {
                if (!StartupManager.SetEnabled(startWithWindows))
                {
                    _suppressConfigEvents = true;
                    ChkStartWithWindows.IsChecked = StartupManager.IsEnabled;
                    _suppressConfigEvents = false;
                    startWithWindows = ChkStartWithWindows.IsChecked == true;
                    Oops.God("写入开机启动项失败，请检查安全软件或权限设置");
                }
            }
            _config.StartWithWindows = startWithWindows;

            Tools3000ConfigService.Save(_config);
            UpdateStartupStatus();
            (Window.GetWindow(this) as MainWindow)?.ApplyToolsSettings();
        }

        private void UpdateStartupStatus()
        {
            if (TextStartupStatus == null)
            {
                return;
            }
            if (!StartupManager.IsEnabled)
            {
                TextStartupStatus.Text = "开机自启：未启用（写入当前用户 Run 启动项，登录后隐藏到托盘）";
                return;
            }
            TextStartupStatus.Text = StartupManager.PointsToCurrentExecutable
                ? "开机自启：已启用 · " + StartupManager.BuildCommand(StartupManager.ExecutablePath, true)
                : "开机自启：已启用，但指向旧程序路径；保存配置可重新注册";
        }

        private void UpdateIndexSettingsSummary()
        {
            if (TextLastIndex == null || _helper == null || _config == null)
            {
                return;
            }
            var count = ToolsIndexService.Count(_helper.connstr, "File");
            var last = _config.LastIndexTime == default(DateTime)
                ? "尚未建立索引"
                : "上次更新 " + _config.LastIndexTime.ToString("yyyy-MM-dd HH:mm");
            TextLastIndex.Text = $"{last} · 当前 {count:N0} 条文件/目录索引";
        }

        private void UpdateModule(string name, bool enabled, string hotkey)
        {
            var module = _config.GetModule(name);
            if (module == null)
            {
                module = new ToolsModuleConfig { Name = name };
                _config.Modules.Add(module);
            }
            module.Enabled = enabled;
            module.Hotkey = (hotkey ?? string.Empty).Trim();
        }

        private void UpdateClipboardModuleState()
        {
            _suppressConfigEvents = true;
            ChkClipMonitor.IsChecked = _config.IsModuleEnabled(Tools3000ConfigService.ClipboardModule);
            _suppressConfigEvents = false;
            if (ChkClipMonitor.IsChecked == true || (_config != null && _config.DownloadClipboardCapture))
            {
                StartClipboardMonitoring();
            }
            else
            {
                StopClipboardMonitoring();
            }
        }

        #endregion

        #region 下载 / 远程控制

        private void BindDownloadUi()
        {
            if (!_downloadLoaded)
            {
                foreach (var task in DownloadStore.Load())
                {
                    _downloadTasks.Add(task);
                }
                _downloadLoaded = true;
            }
            TextDownloadFolder.Text = Tools3000ConfigService.ExpandPath(_config.DownloadFolder);
            _suppressConfigEvents = true;
            ChkDownloadClipboard.IsChecked = _config.DownloadClipboardCapture;
            ChkDownloadAutoStart.IsChecked = _config.DownloadAutoStart;
            _suppressConfigEvents = false;
        }

        private void BindRemoteUi()
        {
            TextRemotePort.Text = _config.RemotePort.ToString();
            TextRemotePsk.Text = string.IsNullOrWhiteSpace(_config.RemotePsk) ? GeneratePsk() : _config.RemotePsk;
            TextRemoteConnectPort.Text = _config.RemotePort.ToString();
            TextRemoteConnectPsk.Text = TextRemotePsk.Text;
            TextRemoteDiscoveryPort.Text = _config.RemoteDiscoveryPort.ToString();
            TextRemoteLocal.Text = "未监听";
            TextRemoteStatus.Text = "未连接";

            _suppressConfigEvents = true;
            ChkRemoteRequireApproval.IsChecked = _config.RemoteRequireApproval;
            ChkRemoteAutoApprove.IsChecked = _config.RemoteAutoApproveTrusted;
            ChkRemoteKvmEdge.IsChecked = _config.RemoteKvmEdgeEnabled;
            _suppressConfigEvents = false;
            UpdateRemoteIdentityText();
            RefreshTrustedDevices();
            UpdateAdminBanner();
        }

        private void UpdateRemoteIdentityText()
        {
            try
            {
                var fingerprint = SecureP2PTransport.LocalDeviceFingerprint;
                var shortFingerprint = string.IsNullOrEmpty(fingerprint)
                    ? "未知"
                    : fingerprint.Substring(0, Math.Min(16, fingerprint.Length)) + "…";
                TextRemoteIdentity.Text =
                    "本机身份：" + Environment.MachineName + " · 指纹 " + shortFingerprint +
                    "（首次连接核对 6 位验证码并勾选“记住此设备”后，双方都会记住该指纹）";
            }
            catch (Exception ex)
            {
                TextRemoteIdentity.Text = "本机身份：读取失败 " + ex.Message;
            }
        }

        private void RefreshTrustedDevices()
        {
            if (ListTrustedDevices == null)
            {
                return;
            }
            try
            {
                ListTrustedDevices.ItemsSource = RemoteTrustStore.GetEntries();
            }
            catch
            {
                ListTrustedDevices.ItemsSource = null;
            }
        }

        private void ChkRemoteSecurity_Changed(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents || _config == null)
            {
                return;
            }
            _config.RemoteAutoApproveTrusted = ChkRemoteAutoApprove.IsChecked == true;
            _config.RemoteKvmEdgeEnabled = ChkRemoteKvmEdge.IsChecked == true;
            Tools3000ConfigService.Save(_config);
            if (_remoteHost != null)
            {
                _remoteHost.AutoApproveTrusted = _config.RemoteAutoApproveTrusted;
            }
        }

        private void ListTrustedDevices_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var entry = ListTrustedDevices.SelectedItem as RemoteTrustEntry;
            if (entry == null)
            {
                return;
            }
            if (!entry.IsHostRole)
            {
                TextRemoteHost.Text = entry.Host;
                if (entry.Port > 0)
                {
                    TextRemoteConnectPort.Text = entry.Port.ToString();
                }
                if (!string.IsNullOrWhiteSpace(entry.Psk))
                {
                    TextRemoteConnectPsk.Text = entry.Psk;
                }
                TextRemoteStatus.Text = "已选择可信设备：" + entry.Host + ":" + entry.Port + "，可直接一键直连";
            }
            else
            {
                TextRemoteStatus.Text = "该记录是曾来控本机的设备：" + entry.Host +
                                        "；如需反向连接，请填写对方的监听地址和密钥。";
            }
        }

        private void BtnTrustRefresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshTrustedDevices();
        }

        private void BtnTrustFill_Click(object sender, RoutedEventArgs e)
        {
            var entry = ListTrustedDevices.SelectedItem as RemoteTrustEntry;
            if (entry == null)
            {
                TextRemoteStatus.Text = "请先在可信设备列表里选择一台设备";
                return;
            }
            ListTrustedDevices_SelectionChanged(ListTrustedDevices, null);
        }

        private void BtnTrustConnect_Click(object sender, RoutedEventArgs e)
        {
            var entry = ListTrustedDevices.SelectedItem as RemoteTrustEntry;
            if (entry == null)
            {
                TextRemoteStatus.Text = "请先在可信设备列表里选择一台设备";
                return;
            }
            if (entry.IsHostRole || string.IsNullOrWhiteSpace(entry.Psk) || entry.Port <= 0)
            {
                ListTrustedDevices_SelectionChanged(ListTrustedDevices, null);
                TextRemoteStatus.Text = "该记录没有可直接使用的监听地址或密钥，请补充连接信息后再连接";
                return;
            }
            TextRemoteHost.Text = entry.Host;
            TextRemoteConnectPort.Text = entry.Port.ToString();
            TextRemoteConnectPsk.Text = entry.Psk;
            ConnectRemote(entry.Host, entry.Port, entry.Psk);
        }

        private void BtnTrustRemove_Click(object sender, RoutedEventArgs e)
        {
            var entry = ListTrustedDevices.SelectedItem as RemoteTrustEntry;
            if (entry == null)
            {
                TextRemoteStatus.Text = "请先选择要移除的可信设备";
                return;
            }
            var confirm = MessageBox.Show(
                Window.GetWindow(this),
                "移除可信设备“" + (string.IsNullOrWhiteSpace(entry.Name) ? entry.Host : entry.Name) +
                "”后，下次连接需要重新核对验证码。是否继续？",
                "移除可信设备",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.OK)
            {
                return;
            }
            RemoteTrustStore.Forget(entry);
            RefreshTrustedDevices();
            TextRemoteStatus.Text = "已移除可信设备";
        }

        private void UpdateAdminBanner()
        {
            // 非管理员时，被控端无法向已提升权限的窗口注入输入，用黄条提前告知。
            RemoteAdminBanner.Visibility = ElevationHelper.IsElevated
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void ChkRemoteRequireApproval_Changed(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents || _config == null)
            {
                return;
            }
            _config.RemoteRequireApproval = ChkRemoteRequireApproval.IsChecked == true;
            Tools3000ConfigService.Save(_config);
            if (_remoteHost != null)
            {
                _remoteHost.ApprovalHandler = _config.RemoteRequireApproval
                    ? (Func<RemoteApprovalInfo, bool>)ShowRemoteApproval
                    : null;
            }
        }

        private bool ShowRemoteApproval(RemoteApprovalInfo info)
        {
            var dispatcher = Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                return false;
            }
            return (bool)dispatcher.Invoke(new Func<bool>(() =>
            {
                var owner = Window.GetWindow(this);
                var dialog = new RemoteApprovalWindow(info);
                if (owner != null)
                {
                    dialog.Owner = owner;
                }
                return dialog.ShowDialog() == true;
            }));
        }

        private void BtnRestartAsAdmin_Click(object sender, RoutedEventArgs e)
        {
            var confirm = MessageBox.Show(
                Window.GetWindow(this),
                "将以管理员身份重新启动 SmartSqlTools。当前未保存的界面状态会丢失，是否继续？",
                "以管理员重启",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.OK)
            {
                return;
            }

            string error;
            if (!ElevationHelper.RestartElevated(out error))
            {
                TextRemoteStatus.Text = "以管理员重启失败：" + error;
                return;
            }

            // 新进程已启动，关闭当前实例。
            var window = Window.GetWindow(this);
            if (window != null)
            {
                window.Close();
            }
            Application.Current?.Shutdown();
        }

        private void BtnDownloadAdd_Click(object sender, RoutedEventArgs e)
        {
            var url = (TextDownloadUrl.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                TextDownloadStatus.Text = "请先粘贴下载链接或选择种子文件";
                return;
            }
            if (AddDownload(url, true))
            {
                TextDownloadUrl.Clear();
            }
        }

        private void BtnDownloadTorrentFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "BitTorrent 种子|*.torrent",
                Title = "打开种子文件"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }
            AddTorrentFile(dialog.FileName, true);
        }

        private void ChkDownloadClipboard_Changed(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents || _config == null)
            {
                return;
            }
            _config.DownloadClipboardCapture = ChkDownloadClipboard.IsChecked == true;
            _config.DownloadAutoStart = ChkDownloadAutoStart.IsChecked == true;
            Tools3000ConfigService.Save(_config);
            if (_config.DownloadClipboardCapture || ChkClipMonitor.IsChecked == true)
            {
                StartClipboardMonitoring();
            }
            else
            {
                StopClipboardMonitoring();
            }
        }

        /// <summary>
        /// 统一入口：按输入类型分流到 HTTP/FTP 直链、magnet 或本地 .torrent。
        /// </summary>
        private bool AddDownload(string input, bool autoStart)
        {
            input = (input ?? string.Empty).Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            string torrentPath;
            if (IsLocalTorrentPath(input, out torrentPath))
            {
                return AddTorrentFile(torrentPath, autoStart);
            }

            var folder = ResolveDownloadFolder();
            if (folder == null)
            {
                return false;
            }

            var path = MakeUniquePath(folder, GuessFileName(input));
            var task = new DownloadTask
            {
                Url = input,
                FileName = Path.GetFileName(path),
                SavePath = path
            };
            _downloadTasks.Insert(0, task);
            if (autoStart)
            {
                StartDownload(task);
            }
            else
            {
                task.Prepare();
                PersistDownloads();
                TextDownloadStatus.Text = "已加入队列：" + task.FileName;
            }
            return true;
        }

        private bool AddTorrentFile(string path, bool autoStart)
        {
            TorrentDocument document;
            try
            {
                document = TorrentDocument.Load(path);
            }
            catch (Exception ex)
            {
                TextDownloadStatus.Text = "种子文件无法解析：" + ex.Message;
                return false;
            }

            var folder = ResolveDownloadFolder();
            if (folder == null)
            {
                return false;
            }
            var target = MakeUniquePath(folder, Sanitize(document.Name));
            var task = new DownloadTask
            {
                Url = path,
                FileName = Path.GetFileName(target),
                SavePath = target
            };
            _downloadTasks.Insert(0, task);
            if (autoStart)
            {
                StartDownload(task);
            }
            else
            {
                task.Prepare();
                PersistDownloads();
                TextDownloadStatus.Text = "已加入队列：" + task.FileName;
            }
            return true;
        }

        private string ResolveDownloadFolder()
        {
            var folder = Tools3000ConfigService.ExpandPath((TextDownloadFolder.Text ?? string.Empty).Trim());
            if (string.IsNullOrWhiteSpace(folder))
            {
                folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Downloads",
                    "SmartSqlTools下载");
            }
            try
            {
                Directory.CreateDirectory(folder);
                return folder;
            }
            catch (Exception ex)
            {
                TextDownloadStatus.Text = "下载目录不可用：" + ex.Message;
                return null;
            }
        }

        private static bool IsLocalTorrentPath(string input, out string path)
        {
            path = null;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }
            if (input.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (Uri.TryCreate(input, UriKind.Absolute, out uri))
                {
                    path = uri.LocalPath;
                }
            }
            else if (File.Exists(input))
            {
                path = input;
            }
            return !string.IsNullOrWhiteSpace(path) &&
                   path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) &&
                   File.Exists(path);
        }

        private void DownloadArea_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ||
                       e.Data.GetDataPresent(DataFormats.Text) ||
                       e.Data.GetDataPresent(DataFormats.UnicodeText)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void DownloadArea_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null)
                {
                    return;
                }
                var added = 0;
                foreach (var file in files)
                {
                    string torrentPath;
                    if (IsLocalTorrentPath(file, out torrentPath) && AddTorrentFile(torrentPath, true))
                    {
                        added++;
                    }
                }
                TextDownloadStatus.Text = added > 0
                    ? $"已从拖放添加 {added} 个种子任务"
                    : "仅支持拖放 .torrent 种子文件或链接文本";
                return;
            }
            var text = e.Data.GetData(DataFormats.UnicodeText) as string ??
                       e.Data.GetData(DataFormats.Text) as string;
            if (!string.IsNullOrWhiteSpace(text) && AddDownload(text, true))
            {
                TextDownloadStatus.Text = "已从拖放添加下载任务";
            }
        }

        private void BtnDownloadResume_Click(object sender, RoutedEventArgs e)
        {
            var task = GridDownloads.SelectedItem as DownloadTask;
            if (task == null)
            {
                TextDownloadStatus.Text = "请先选择一个下载任务";
                return;
            }
            if (_downloadEngines.ContainsKey(task.Id))
            {
                TextDownloadStatus.Text = "该任务正在运行";
                return;
            }
            if (!string.IsNullOrWhiteSpace(task.SavePath) && File.Exists(task.SavePath))
            {
                TextDownloadStatus.Text = "目标文件已存在：" + task.SavePath;
                return;
            }
            StartDownload(task);
        }

        private void BtnDownloadPause_Click(object sender, RoutedEventArgs e)
        {
            var task = GridDownloads.SelectedItem as DownloadTask;
            if (task == null)
            {
                TextDownloadStatus.Text = "请先选择一个下载任务";
                return;
            }
            DownloadEngine engine;
            if (_downloadEngines.TryGetValue(task.Id, out engine))
            {
                engine.Cancel();
                TextDownloadStatus.Text = "已暂停：" + task.FileName;
            }
        }

        private void BtnDownloadRemove_Click(object sender, RoutedEventArgs e)
        {
            var task = GridDownloads.SelectedItem as DownloadTask;
            if (task == null)
            {
                return;
            }
            DownloadEngine engine;
            if (_downloadEngines.TryGetValue(task.Id, out engine))
            {
                engine.Cancel();
                _downloadEngines.Remove(task.Id);
            }
            _downloadTasks.Remove(task);
            PersistDownloads();
            TextDownloadStatus.Text = "已移除任务（未删除已下载文件）";
        }

        private void BtnDownloadFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new CommonOpenFileDialog { IsFolderPicker = true };
            var current = Tools3000ConfigService.ExpandPath((TextDownloadFolder.Text ?? string.Empty).Trim());
            if (Directory.Exists(current))
            {
                dialog.InitialDirectory = current;
            }
            if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
            {
                TextDownloadFolder.Text = dialog.FileName;
                _config.DownloadFolder = dialog.FileName;
                Tools3000ConfigService.Save(_config);
            }
        }

        private void BtnOpenDownloadFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var folder = Tools3000ConfigService.ExpandPath((TextDownloadFolder.Text ?? string.Empty).Trim());
                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                }
                Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception ex)
            {
                TextDownloadStatus.Text = "打开目录失败：" + ex.Message;
            }
        }

        private void StartDownload(DownloadTask task)
        {
            if (task == null || _downloadEngines.ContainsKey(task.Id))
            {
                return;
            }
            try
            {
                var dir = Path.GetDirectoryName(task.SavePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }
            catch (Exception ex)
            {
                task.Fail(ex.Message);
                TextDownloadStatus.Text = "创建目录失败：" + ex.Message;
                return;
            }

            var engine = new DownloadEngine(task);
            engine.Completed += (s, args) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    DownloadEngine unused;
                    if (_downloadEngines.TryGetValue(task.Id, out unused))
                    {
                        _downloadEngines.Remove(task.Id);
                    }
                    PersistDownloads();
                    TextDownloadStatus.Text = task.FileName + "：" + args.Message;
                }));
            };
            _downloadEngines[task.Id] = engine;
            task.Prepare();
            engine.Start();
            TextDownloadStatus.Text = "开始下载：" + task.FileName;
            PersistDownloads();
        }

        private void PersistDownloads()
        {
            DownloadStore.Save(_downloadTasks);
        }

        private static string GuessFileName(string url)
        {
            if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                var match = System.Text.RegularExpressions.Regex.Match(url, "[?&]dn=([^&]+)");
                if (match.Success)
                {
                    return Sanitize(Uri.UnescapeDataString(match.Groups[1].Value));
                }
                var hash = System.Text.RegularExpressions.Regex.Match(url, "btih:([0-9a-zA-Z]+)");
                var suffix = hash.Success
                    ? hash.Groups[1].Value.Substring(0, Math.Min(8, hash.Groups[1].Value.Length))
                    : DateTime.Now.ToString("yyyyMMddHHmmss");
                return "magnet_" + suffix;
            }

            try
            {
                var uri = new Uri(url);
                var name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return Sanitize(name);
                }
                return Sanitize(uri.Host) + "_" + DateTime.Now.ToString("yyyyMMddHHmmss");
            }
            catch
            {
                return "download_" + DateTime.Now.ToString("yyyyMMddHHmmss");
            }
        }

        private static string Sanitize(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "download";
            }
            name = Path.GetInvalidFileNameChars().Aggregate(name, (current, c) => current.Replace(c, '_'));
            return name.Trim().TrimEnd('.');
        }

        private static string MakeUniquePath(string folder, string fileName)
        {
            var path = Path.Combine(folder, fileName);
            if (!File.Exists(path))
            {
                return path;
            }
            var baseName = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            for (var i = 1; i < 1000; i++)
            {
                var candidate = Path.Combine(folder, $"{baseName} ({i}){extension}");
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }
            return path;
        }

        private void BtnRemoteGeneratePsk_Click(object sender, RoutedEventArgs e)
        {
            TextRemotePsk.Text = GeneratePsk();
            TextRemoteConnectPsk.Text = TextRemotePsk.Text;
            TextRemoteStatus.Text = "已生成新的预共享密钥，启动或连接时生效";
        }

        private static string GeneratePsk()
        {
            var bytes = new byte[12];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(bytes);
            }
            return BitConverter.ToString(bytes).Replace("-", string.Empty);
        }

        private void BtnRemoteStart_Click(object sender, RoutedEventArgs e)
        {
            if (_remoteHost != null)
            {
                TextRemoteStatus.Text = "已在监听";
                return;
            }
            int port;
            if (!int.TryParse((TextRemotePort.Text ?? string.Empty).Trim(), out port) || port < 1024 || port > 65535)
            {
                TextRemoteStatus.Text = "端口需在 1024-65535 之间";
                return;
            }
            var psk = (TextRemotePsk.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(psk))
            {
                psk = GeneratePsk();
                TextRemotePsk.Text = psk;
                TextRemoteConnectPsk.Text = psk;
            }
            int discoveryPort;
            if (!int.TryParse((TextRemoteDiscoveryPort.Text ?? string.Empty).Trim(), out discoveryPort) ||
                discoveryPort < 1024 || discoveryPort > 65535)
            {
                TextRemoteStatus.Text = "发现端口需在 1024-65535 之间";
                return;
            }

            _config.RemotePort = port;
            _config.RemotePsk = psk;
            _config.RemoteDiscoveryPort = discoveryPort;
            Tools3000ConfigService.Save(_config);

            _remoteHost = new RemoteHostServer(port, psk);
            _remoteHost.AutoApproveTrusted = _config.RemoteAutoApproveTrusted;
            _remoteHost.DiscoveryPort = discoveryPort;
            _remoteHost.StatusChanged += RemoteHost_StatusChanged;
            if (_config.RemoteRequireApproval)
            {
                _remoteHost.ApprovalHandler = ShowRemoteApproval;
            }
            try
            {
                _remoteHost.Start();
            }
            catch (Exception ex)
            {
                _remoteHost.StatusChanged -= RemoteHost_StatusChanged;
                _remoteHost.Dispose();
                _remoteHost = null;
                TextRemoteStatus.Text = "启动失败：" + ex.Message;
                Oops.God("远程控制启动失败：" + ex.Message);
                return;
            }

            TextRemoteConnectPort.Text = port.ToString();
            TextRemoteConnectPsk.Text = psk;
            var addresses = GetLocalIPv4List();
            TextRemoteLocal.Text = "监听中 · " + string.Join(" / ", addresses.Select(ip => ip + ":" + port)) +
                                   " · 发现端口 UDP " + discoveryPort + " · 密钥 " + psk;
            TextRemoteStatus.Text = "被控端已就绪，等待连接（同一网段可在控制端点“扫描局域网”）";
        }

        private async void BtnRemoteScan_Click(object sender, RoutedEventArgs e)
        {
            int discoveryPort;
            if (!int.TryParse((TextRemoteDiscoveryPort.Text ?? string.Empty).Trim(), out discoveryPort) ||
                discoveryPort < 1024 || discoveryPort > 65535)
            {
                TextRemoteStatus.Text = "发现端口需在 1024-65535 之间";
                return;
            }
            _config.RemoteDiscoveryPort = discoveryPort;
            Tools3000ConfigService.Save(_config);

            BtnRemoteScan.IsEnabled = false;
            TextRemoteStatus.Text = "正在扫描局域网（UDP " + discoveryPort + "）...";
            try
            {
                var list = await Task.Run(() =>
                    RemoteDiscoveryService.Discover(discoveryPort, TimeSpan.FromSeconds(1.8)));
                CboRemoteDiscovered.ItemsSource = list;
                if (list.Count == 0)
                {
                    TextRemoteStatus.Text = "未发现设备：请确认对方已启动被控端，且 Windows 防火墙放行 UDP " +
                                            discoveryPort + "；也可以直接填写对方 IP。";
                }
                else
                {
                    CboRemoteDiscovered.SelectedIndex = 0;
                    TextRemoteStatus.Text = "发现 " + list.Count +
                                            " 台设备，选择后自动填入地址与端口（首次连接仍需核对验证码）。";
                }
            }
            catch (Exception ex)
            {
                TextRemoteStatus.Text = "扫描失败：" + ex.Message;
            }
            finally
            {
                BtnRemoteScan.IsEnabled = true;
            }
        }

        private void CboRemoteDiscovered_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var info = CboRemoteDiscovered.SelectedItem as RemoteDiscoveryInfo;
            if (info == null)
            {
                return;
            }
            TextRemoteHost.Text = info.Address;
            TextRemoteConnectPort.Text = info.Port.ToString();
            TextRemoteStatus.Text = "已选择 " + (string.IsNullOrWhiteSpace(info.Name) ? info.Address : info.Name) +
                                    "（" + info.Address + ":" + info.Port +
                                    "）；请输入与被控端一致的预共享密钥，首次连接会核对验证码。";
        }

        private void BtnRemoteStop_Click(object sender, RoutedEventArgs e)
        {
            if (_remoteHost == null)
            {
                return;
            }
            _remoteHost.StatusChanged -= RemoteHost_StatusChanged;
            _remoteHost.Dispose();
            _remoteHost = null;
            TextRemoteLocal.Text = "未监听";
            TextRemoteStatus.Text = "已停止监听";
        }

        private void RemoteHost_StatusChanged(object sender, string message)
        {
            Dispatcher.BeginInvoke(new Action(() => { TextRemoteStatus.Text = message; }));
        }

        private void BtnRemoteConnect_Click(object sender, RoutedEventArgs e)
        {
            var host = (TextRemoteHost.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(host))
            {
                TextRemoteStatus.Text = "请填写被控端 IP 或主机名";
                return;
            }
            int port;
            if (!int.TryParse((TextRemoteConnectPort.Text ?? string.Empty).Trim(), out port) || port < 1024 || port > 65535)
            {
                TextRemoteStatus.Text = "端口需在 1024-65535 之间";
                return;
            }
            var psk = (TextRemoteConnectPsk.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(psk))
            {
                TextRemoteStatus.Text = "请填写预共享密钥";
                return;
            }

            ConnectRemote(host, port, psk);
        }

        private void ConnectRemote(string host, int port, string psk)
        {
            _config.RemotePort = port;
            _config.RemotePsk = psk;
            Tools3000ConfigService.Save(_config);

            if (_remoteViewer != null)
            {
                _remoteViewer.Activate();
                return;
            }
            _remoteViewer = new RemoteViewerWindow(
                host, port, psk,
                _config.RemoteRequireApproval,
                _config.RemoteAutoApproveTrusted,
                _config.RemoteKvmEdgeEnabled);
            _remoteViewer.Closed += (s, args) =>
            {
                _remoteViewer = null;
                TextRemoteStatus.Text = "未连接";
                RefreshTrustedDevices();
            };
            _remoteViewer.Show();
            TextRemoteStatus.Text = "正在连接 " + host + ":" + port;
        }

        private static List<string> GetLocalIPv4List()
        {
            var result = new List<string>();
            try
            {
                foreach (var address in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                {
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
                    {
                        continue;
                    }
                    var text = address.ToString();
                    if (text.StartsWith("169.254.", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (!result.Contains(text))
                    {
                        result.Add(text);
                    }
                }
            }
            catch
            {
            }
            return result
                .OrderByDescending(ip => ip.StartsWith("192.168.", StringComparison.Ordinal) ||
                                         ip.StartsWith("10.", StringComparison.Ordinal) ||
                                         ip.StartsWith("172.", StringComparison.Ordinal))
                .ToList();
        }

        #endregion

        #region 全局热键 / 剪贴板监听

        private void RegisterHotkeys()
        {
            _hotkeyManager.UnregisterAll();
            var errors = new List<string>();
            RegisterOne(Tools3000ConfigService.ClipboardModule, errors);
            RegisterOne(Tools3000ConfigService.FileIndexModule, errors);
            RegisterOne(Tools3000ConfigService.ScreenshotModule, errors);
            RegisterOne(Tools3000ConfigService.InputMonitorModule, errors);
            RegisterOne(Tools3000ConfigService.LauncherModule, errors);
            RegisterOne(Tools3000ConfigService.CaptureModule, errors);
            RegisterOne(Tools3000ConfigService.GestureModule, errors);
            RegisterOne(Tools3000ConfigService.TransferModule, errors);

            TextHotkeyStatus.Text = errors.Count == 0
                ? "全局热键已注册"
                : "热键注册失败：" + string.Join("；", errors);
        }

        private void RegisterOne(string module, List<string> errors)
        {
            if (!_config.IsModuleEnabled(module))
            {
                return;
            }
            var gesture = _config.GetHotkey(module);
            if (string.IsNullOrWhiteSpace(gesture))
            {
                return;
            }
            if (!_hotkeyManager.TryRegister(module, gesture, out var error))
            {
                errors.Add($"{module}（{gesture}）{error}");
            }
        }

        private void HotkeyManager_HotkeyPressed(object sender, string module)
        {
            // WM_HOTKEY 是在 HwndSource 的消息钩子里同步回调的，
            // 直接在里面 ShowDialog 会嵌套消息循环，截图/启动器会表现为“没反应”。
            // 统一切到 Dispatcher 队列，等消息钩子返回后再执行。
            Dispatcher.BeginInvoke(new Action(() => ExecuteHotkey(module)), DispatcherPriority.Background);
        }

        private void ExecuteHotkey(string module)
        {
            if (!_loaded)
            {
                return;
            }

            switch (module)
            {
                case Tools3000ConfigService.ClipboardModule:
                    SelectTab(0);
                    return;
                case Tools3000ConfigService.FileIndexModule:
                    SelectTab(1);
                    return;
                case Tools3000ConfigService.ScreenshotModule:
                    SelectTab(2);
                    return;
                case Tools3000ConfigService.InputMonitorModule:
                    SelectTab(3);
                    return;
                case Tools3000ConfigService.LauncherModule:
                    ShowLauncher();
                    return;
                case Tools3000ConfigService.CaptureModule:
                    EnsureWindowVisible();
                    RunCaptureFlow();
                    return;
                case Tools3000ConfigService.GestureModule:
                    ChkGestureEnabled.IsChecked = ChkGestureEnabled.IsChecked != true;
                    return;
                case Tools3000ConfigService.TransferModule:
                    ChkTransferEnabled.IsChecked = ChkTransferEnabled.IsChecked != true;
                    return;
            }

            EnsureWindowVisible();
        }

        private void EnsureWindowVisible()
        {
            var window = Window.GetWindow(this);
            if (window == null)
            {
                return;
            }
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }
            window.Activate();
        }

        private void StartClipboardMonitoring()
        {
            if (_clipboardWatcher.Start(out var error))
            {
                TextClipStatus.Text = "监听剪贴板中...";
            }
            else
            {
                TextClipStatus.Text = error;
            }
        }

        private void StopClipboardMonitoring()
        {
            _clipboardWatcher.Stop();
            TextClipStatus.Text = "监听已关闭";
        }

        private void ChkClipMonitor_Checked(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents)
            {
                return;
            }
            StartClipboardMonitoring();
        }

        private void ChkClipMonitor_Unchecked(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents)
            {
                return;
            }
            // 下载链接捕获也依赖同一个剪贴板监听，关闭历史记录时不要把它一起停掉。
            if (_config != null && _config.DownloadClipboardCapture)
            {
                StartClipboardMonitoring();
                return;
            }
            StopClipboardMonitoring();
        }

        private void ClipboardWatcher_Captured(object sender, ClipboardSnapshot snapshot)
        {
            TryCaptureDownloadFromClipboard(snapshot);
            if (_config == null || !_config.IsModuleEnabled(Tools3000ConfigService.ClipboardModule))
            {
                return;
            }

            var latest = _helper.GetList<ClipboardItem>()
                .OrderByDescending(x => x.CreateTime)
                .FirstOrDefault();
            if (latest != null && string.Equals(latest.Hash, snapshot.Hash, StringComparison.Ordinal))
            {
                return;
            }

            _helper.Add(new ClipboardItem
            {
                ContentType = snapshot.ContentType,
                Content = snapshot.Content,
                Preview = snapshot.Preview,
                Hash = snapshot.Hash,
                IsFavorite = false,
                Tags = string.Empty,
                Remark = string.Empty,
                CreateTime = DateTime.Now
            });

            TrimClipboardHistory();
            RefreshClipboard();
            TextClipStatus.Text = $"已捕获 {snapshot.ContentType} · {DateTime.Now:HH:mm:ss}";
        }

        /// <summary>
        /// 浏览器里“复制下载链接”后自动捕获，行为接近 IDM 的链接嗅探：
        /// 只处理明确的下载型 URL，普通网页链接只填到输入框，不自动开始。
        /// </summary>
        private void TryCaptureDownloadFromClipboard(ClipboardSnapshot snapshot)
        {
            if (_config == null || !_config.DownloadClipboardCapture ||
                snapshot == null || !string.Equals(snapshot.ContentType, "Text", StringComparison.Ordinal))
            {
                return;
            }
            var text = (snapshot.Content ?? string.Empty).Trim();
            if (text.Length == 0 || text.Length > 2048 ||
                string.Equals(text, _lastCapturedDownloadUrl, StringComparison.Ordinal) ||
                !LooksLikeDownloadUrl(text))
            {
                return;
            }
            _lastCapturedDownloadUrl = text;
            if (string.IsNullOrWhiteSpace(TextDownloadUrl.Text))
            {
                TextDownloadUrl.Text = text;
            }
            TextDownloadStatus.Text = _config.DownloadAutoStart
                ? "捕获到下载链接，已自动加入队列"
                : "捕获到下载链接，可点击“添加并下载”";
            if (_config.DownloadAutoStart)
            {
                AddDownload(text, true);
            }
        }

        private static bool LooksLikeDownloadUrl(string text)
        {
            if (text.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
                text.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string path;
            try
            {
                path = new Uri(text).AbsolutePath.ToLowerInvariant();
            }
            catch
            {
                return false;
            }
            var extension = Path.GetExtension(path);
            if (extension == ".zip" || extension == ".rar" || extension == ".7z" ||
                extension == ".exe" || extension == ".msi" || extension == ".iso" ||
                extension == ".apk" || extension == ".dmg" || extension == ".pkg" ||
                extension == ".pdf" || extension == ".epub" ||
                extension == ".mp3" || extension == ".flac" || extension == ".wav" ||
                extension == ".mp4" || extension == ".mkv" || extension == ".avi" ||
                extension == ".tar" || extension == ".gz" || extension == ".bz2" ||
                extension == ".xz" || extension == ".doc" || extension == ".docx" ||
                extension == ".xls" || extension == ".xlsx" || extension == ".ppt" ||
                extension == ".pptx" || extension == ".png" || extension == ".jpg")
            {
                return true;
            }
            return path.Contains("/download") || text.IndexOf("filename=", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void TrimClipboardHistory()
        {
            var max = Math.Max(20, _config.MaxClipboardItems);
            var all = _helper.GetList<ClipboardItem>()
                .OrderByDescending(x => x.CreateTime)
                .ToList();
            foreach (var old in all.Skip(max).Where(x => !x.IsFavorite))
            {
                _helper.Execute("DELETE FROM ClipboardItem WHERE Id = ?", old.Id);
            }
        }

        #endregion

        #region 剪贴板列表

        private void RefreshClipboard()
        {
            _clipboardItems = _helper.GetList<ClipboardItem>()
                .OrderByDescending(x => x.IsFavorite)
                .ThenByDescending(x => x.CreateTime)
                .ToList();
            ApplyClipboardFilter();
        }

        private void ApplyClipboardFilter()
        {
            var keyword = (SearchClip.Text ?? string.Empty).Trim();
            IEnumerable<ClipboardItem> query = _clipboardItems;
            if (keyword.Length > 0)
            {
                query = query.Where(x =>
                    Contains(x.Preview, keyword) ||
                    Contains(x.Content, keyword) ||
                    Contains(x.Tags, keyword) ||
                    Contains(x.Remark, keyword));
            }
            var list = query.ToList();
            GridClip.ItemsSource = list;
            TextClipStatus.Text = $"共 {list.Count} 条";
        }

        private void SearchClip_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loaded)
            {
                ApplyClipboardFilter();
            }
        }

        private void BtnRefreshClip_Click(object sender, RoutedEventArgs e)
        {
            RefreshClipboard();
        }

        private void ClipFavorite_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ClipboardItem item)
            {
                _helper.Update(item);
            }
        }

        private void GridClip_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction != DataGridEditAction.Commit)
            {
                return;
            }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (e.Row.Item is ClipboardItem item)
                {
                    _helper.Update(item);
                }
            }), DispatcherPriority.Background);
        }

        private void BtnCopyClip_Click(object sender, RoutedEventArgs e)
        {
            if (!(GridClip.SelectedItem is ClipboardItem item))
            {
                Oops.Oh("请先选择一条剪贴板记录");
                return;
            }
            try
            {
                _clipboardWatcher.SuppressFor();
                if (item.ContentType == "Image")
                {
                    if (!File.Exists(item.Content))
                    {
                        Oops.Oh("图片文件已不存在");
                        return;
                    }
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.UriSource = new Uri(item.Content, UriKind.Absolute);
                    bitmap.EndInit();
                    Clipboard.SetImage(bitmap);
                }
                else if (item.ContentType == "Files")
                {
                    var files = new StringCollection();
                    foreach (var line in (item.Content ?? string.Empty)
                        .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        files.Add(line);
                    }
                    Clipboard.SetFileDropList(files);
                }
                else
                {
                    Clipboard.SetText(item.Content ?? string.Empty);
                }
                Oops.Success("已复制到剪贴板");
            }
            catch (Exception ex)
            {
                Oops.God("复制失败：" + ex.Message);
            }
        }

        private void BtnDeleteClip_Click(object sender, RoutedEventArgs e)
        {
            if (!(GridClip.SelectedItem is ClipboardItem item))
            {
                Oops.Oh("请先选择一条剪贴板记录");
                return;
            }
            if (MessageBox.Show("确定删除这条剪贴板记录？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }
            _helper.Execute("DELETE FROM ClipboardItem WHERE Id = ?", item.Id);
            RefreshClipboard();
        }

        private void BtnClearClip_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("确定清空全部剪贴板历史（包含收藏）？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }
            _helper.Execute("DELETE FROM ClipboardItem");
            RefreshClipboard();
        }

        private void BtnExportClipExcel_Click(object sender, RoutedEventArgs e)
        {
            ExportClipboard(".xlsx");
        }

        private void BtnExportClipMarkdown_Click(object sender, RoutedEventArgs e)
        {
            ExportClipboard(".md");
        }

        private void ExportClipboard(string ext)
        {
            var items = (GridClip.ItemsSource as IEnumerable<ClipboardItem>)?.ToList() ?? new List<ClipboardItem>();
            if (items.Count == 0)
            {
                Oops.Oh("当前没有可导出的数据");
                return;
            }
            var dialog = new SaveFileDialog
            {
                Filter = ext == ".xlsx" ? "Excel 文件|*.xlsx" : "Markdown 文件|*.md",
                FileName = $"剪贴板历史_{DateTime.Now:yyyyMMddHHmmss}{ext}"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var headers = new List<string> { "时间", "类型", "内容", "标签", "备注", "收藏" };
            var rows = items.Select(x => new[]
            {
                x.CreateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                x.TypeText,
                x.ContentType == "Image" ? x.Preview + " " + x.Content : x.Content,
                x.Tags,
                x.Remark,
                x.IsFavorite ? "是" : "否"
            }).ToList();

            try
            {
                if (ext == ".xlsx")
                {
                    GenericTableDoc.ExportExcel(dialog.FileName, "剪贴板历史", headers, rows);
                }
                else
                {
                    GenericTableDoc.ExportMarkdown(dialog.FileName, "剪贴板历史", headers, rows);
                }
                Oops.Success("导出完成：" + Path.GetFileName(dialog.FileName));
            }
            catch (Exception ex)
            {
                Oops.God("导出失败：" + ex.Message);
            }
        }

        #endregion

        #region 文件 / 截图索引

        private async void BtnIndexFile_Click(object sender, RoutedEventArgs e)
        {
            await RunIndexAsync("File", TextFileRoot.Text, false);
        }

        private async void BtnIndexShot_Click(object sender, RoutedEventArgs e)
        {
            await RunIndexAsync("Screenshot", TextShotRoot.Text, false);
        }

        private async Task RunIndexAsync(string kind, string rootText, bool auto)
        {
            if (_indexCts != null)
            {
                if (!auto)
                {
                    Oops.Oh("已有索引任务正在运行");
                }
                return;
            }

            var roots = GetIndexRoots(kind, rootText);
            if (roots.Count == 0)
            {
                if (!auto)
                {
                    Oops.Oh("目录不存在，请先选择有效目录");
                }
                return;
            }

            var useMft = ChkMft.IsChecked == true;
            _indexCts = new CancellationTokenSource();
            var token = _indexCts.Token;
            SetIndexBusy(true, kind);
            SetIndexStatus(kind, auto ? "正在后台更新索引..." : "正在建立索引...");

            try
            {
                IProgress<string> progress = new Progress<string>(message => SetIndexStatus(kind, message));
                var totalItems = 0;
                var rootNames = new List<string>();

                for (var i = 0; i < roots.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var root = roots[i];
                    var prefix = roots.Count > 1 ? $"({i + 1}/{roots.Count}) " : string.Empty;
                    SetIndexStatus(kind, $"{prefix}正在扫描 {root} ...");

                    var result = await Task.Run(
                        () => ToolsFileIndexer.Index(root, kind, useMft, progress.Report, token), token);
                    token.ThrowIfCancellationRequested();

                    SetIndexStatus(kind, $"{prefix}正在写入 {root} 索引...");
                    await Task.Run(
                        () => ToolsIndexService.ReplaceRoot(_helper.connstr, kind, root, result.Items,
                            progress.Report, token), token);

                    if (kind == "File" && ChkContentIndex.IsChecked == true)
                    {
                        SetIndexStatus(kind, $"{prefix}正在提取正文（文本类 / docx）...");
                        var maxFiles = _config?.ContentIndexMaxFiles ?? 5000;
                        var maxKb = _config?.ContentMaxFileKb ?? 512;
                        var docs = await Task.Run(
                            () => ToolsContentIndexer.Extract(result.Items, root, maxFiles, maxKb,
                                progress.Report, token), token);
                        token.ThrowIfCancellationRequested();
                        var inserted = ToolsContentIndexer.ReplaceRoot(_helper, root, docs, progress.Report, token);
                        result.Message = $"{result.Message}；正文索引 {inserted} 篇";
                    }

                    totalItems += result.Items.Count;
                    var name = Path.GetFileName(root.TrimEnd('\\'));
                    rootNames.Add(string.IsNullOrEmpty(name) ? root : name);
                }

                await Task.Run(() => ToolsIndexService.PruneRoots(_helper.connstr, kind, roots), token);

                if (kind == "File")
                {
                    _config.LastIndexTime = DateTime.Now;
                    Tools3000ConfigService.Save(_config);
                    LauncherFileCache.Invalidate();
                }

                var message = $"{roots.Count} 个目录 · {totalItems:N0} 个条目";
                if (rootNames.Count > 0)
                {
                    message += " · " + string.Join("、", rootNames.Take(6));
                }
                RefreshIndex(kind);
                SetIndexStatus(kind, message);
                UpdateIndexSettingsSummary();
                if (!auto)
                {
                    Oops.Success("索引完成：" + message);
                }
            }
            catch (OperationCanceledException)
            {
                SetIndexStatus(kind, "索引已停止");
            }
            catch (Exception ex)
            {
                SetIndexStatus(kind, "索引失败：" + ex.Message);
                if (!auto)
                {
                    Oops.God("索引失败：" + ex.Message);
                }
            }
            finally
            {
                _indexCts?.Dispose();
                _indexCts = null;
                SetIndexBusy(false, kind);
            }
        }

        private List<string> GetIndexRoots(string kind, string rootText)
        {
            var roots = new List<string>();
            if (kind == "File" && ChkIndexAllDrives.IsChecked == true)
            {
                return ToolsIndexService.GetFileRoots(new Tools3000Config { IndexAllDrives = true });
            }
            foreach (var part in (rootText ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var root = ToolsIndexService.NormalizeRoot(part);
                    if (!string.IsNullOrEmpty(root) && Directory.Exists(root) &&
                        !roots.Contains(root, StringComparer.OrdinalIgnoreCase))
                    {
                        roots.Add(root);
                    }
                }
                catch
                {
                }
            }
            return roots;
        }

        private void SetIndexBusy(bool busy, string kind)
        {
            if (kind == "File")
            {
                BtnIndexFile.IsEnabled = !busy;
                BtnStopFileIndex.IsEnabled = busy;
            }
            else
            {
                BtnIndexShot.IsEnabled = !busy;
                BtnStopShotIndex.IsEnabled = busy;
            }
        }

        private void SetIndexStatus(string kind, string message)
        {
            if (kind == "File")
            {
                TextFileStatus.Text = message;
            }
            else
            {
                TextShotStatus.Text = message;
            }
        }

        private void BtnStopIndex_Click(object sender, RoutedEventArgs e)
        {
            StopIndex();
        }

        private void StopIndex()
        {
            _indexCts?.Cancel();
        }

        private void RefreshIndex(string kind)
        {
            // 全盘索引可能有几十万条，管理列表只加载最近 5000 条，搜索走启动器缓存/正文索引。
            if (kind == "File")
            {
                _fileIndexTotal = ToolsIndexService.Count(_helper.connstr, "File");
                _fileItems = _helper.db.Query<ToolsIndexItem>(
                    "SELECT * FROM ToolsIndexItem WHERE Kind = ? ORDER BY IsFavorite DESC, ModifiedTime DESC LIMIT 5000",
                    "File");
                ApplyIndexFilter("File");
            }
            else
            {
                _shotItems = _helper.db.Query<ToolsIndexItem>(
                    "SELECT * FROM ToolsIndexItem WHERE Kind = ? ORDER BY IsFavorite DESC, ModifiedTime DESC LIMIT 5000",
                    "Screenshot");
                ApplyIndexFilter("Screenshot");
            }
        }

        private void ApplyIndexFilter(string kind)
        {
            var keyword = (kind == "File" ? SearchFile.Text : SearchShot.Text) ?? string.Empty;
            keyword = keyword.Trim();
            var source = kind == "File" ? _fileItems : _shotItems;
            IEnumerable<ToolsIndexItem> query = source;
            var contentNote = string.Empty;

            if (keyword.Length > 0)
            {
                var useContent = kind == "File" && ChkContentSearch.IsChecked == true;
                if (useContent && keyword.Length >= 3)
                {
                    var hits = ToolsContentIndexer.Search(_helper, keyword, 2000);
                    var hitPaths = new HashSet<string>(
                        hits.Select(x => x.FullPath), StringComparer.OrdinalIgnoreCase);
                    query = query.Where(x => MatchesIndexKeyword(x, keyword) || hitPaths.Contains(x.FullPath));
                    if (hits.Count == 0)
                    {
                        contentNote = "正文无命中";
                    }
                    else
                    {
                        var snippet = (hits[0].Snippet ?? string.Empty).Replace("[", string.Empty).Replace("]", string.Empty);
                        if (snippet.Length > 100)
                        {
                            snippet = snippet.Substring(0, 100) + "…";
                        }
                        contentNote = $"正文命中 {hits.Count} 条 · {snippet}";
                    }
                }
                else
                {
                    query = query.Where(x => MatchesIndexKeyword(x, keyword));
                    if (useContent)
                    {
                        contentNote = "正文搜索至少输入 3 个字符，已按文件名筛选";
                    }
                }
            }

            var list = query.ToList();
            if (kind == "File")
            {
                GridFile.ItemsSource = list;
                if (contentNote.Length > 0)
                {
                    TextFileStatus.Text = $"共 {list.Count} 条 · {contentNote}";
                }
                else if (keyword.Length == 0 && _fileIndexTotal > list.Count)
                {
                    TextFileStatus.Text = $"共 {_fileIndexTotal:N0} 条索引，列表显示最近 {list.Count:N0} 条";
                }
                else
                {
                    TextFileStatus.Text = $"共 {list.Count:N0} 条";
                }
            }
            else
            {
                GridShot.ItemsSource = list;
                TextShotStatus.Text = $"共 {list.Count} 条";
            }
        }

        private static bool MatchesIndexKeyword(ToolsIndexItem item, string keyword)
        {
            return Contains(item.FileName, keyword) ||
                   Contains(item.FullPath, keyword) ||
                   Contains(item.Tags, keyword) ||
                   Contains(item.Remark, keyword);
        }

        private void SearchFile_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loaded)
            {
                ApplyIndexFilter("File");
            }
        }

        private void SearchShot_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loaded)
            {
                ApplyIndexFilter("Screenshot");
            }
        }

        private void BtnRefreshFile_Click(object sender, RoutedEventArgs e)
        {
            RefreshIndex("File");
        }

        private void BtnRefreshShot_Click(object sender, RoutedEventArgs e)
        {
            RefreshIndex("Screenshot");
        }

        private void IndexFavorite_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ToolsIndexItem item)
            {
                _helper.Update(item);
            }
        }

        private void GridFile_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            PersistIndexEdit(e);
        }

        private void GridShot_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            PersistIndexEdit(e);
        }

        private void PersistIndexEdit(DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction != DataGridEditAction.Commit)
            {
                return;
            }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (e.Row.Item is ToolsIndexItem item)
                {
                    _helper.Update(item);
                }
            }), DispatcherPriority.Background);
        }

        private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
        {
            OpenIndexItem(GridFile.SelectedItem as ToolsIndexItem);
        }

        private void BtnOpenShot_Click(object sender, RoutedEventArgs e)
        {
            OpenIndexItem(GridShot.SelectedItem as ToolsIndexItem);
        }

        private void OpenIndexItem(ToolsIndexItem item)
        {
            if (item == null)
            {
                Oops.Oh("请先选择一条记录");
                return;
            }
            if (!File.Exists(item.FullPath))
            {
                Oops.Oh("文件已不存在：" + item.FullPath);
                return;
            }
            Process.Start("explorer.exe", $"/select,\"{item.FullPath}\"");
        }

        private void GridFile_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space)
            {
                PreviewGridItem(GridFile);
                e.Handled = true;
            }
        }

        private void GridShot_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space)
            {
                PreviewGridItem(GridShot);
                e.Handled = true;
            }
        }

        private void PreviewGridItem(DataGrid grid)
        {
            if (!(grid.SelectedItem is ToolsIndexItem item))
            {
                return;
            }
            if (!File.Exists(item.FullPath))
            {
                Oops.Oh("文件已不存在：" + item.FullPath);
                return;
            }
            FilePreviewWindow.ShowPreview(Window.GetWindow(this), item.FullPath);
        }

        private void BtnDeleteFile_Click(object sender, RoutedEventArgs e)
        {
            RemoveIndexItem(GridFile.SelectedItem as ToolsIndexItem, "File");
        }

        private void BtnDeleteShot_Click(object sender, RoutedEventArgs e)
        {
            RemoveIndexItem(GridShot.SelectedItem as ToolsIndexItem, "Screenshot");
        }

        private void RemoveIndexItem(ToolsIndexItem item, string kind)
        {
            if (item == null)
            {
                Oops.Oh("请先选择一条记录");
                return;
            }
            if (MessageBox.Show("只从索引中移除该记录，不会删除磁盘文件，确定继续？", "确认",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }
            _helper.Execute("DELETE FROM ToolsIndexItem WHERE Id = ?", item.Id);
            RefreshIndex(kind);
        }

        private void BtnExportFileExcel_Click(object sender, RoutedEventArgs e)
        {
            ExportIndex("File", ".xlsx");
        }

        private void BtnExportFileMarkdown_Click(object sender, RoutedEventArgs e)
        {
            ExportIndex("File", ".md");
        }

        private void BtnExportShotExcel_Click(object sender, RoutedEventArgs e)
        {
            ExportIndex("Screenshot", ".xlsx");
        }

        private void BtnExportShotMarkdown_Click(object sender, RoutedEventArgs e)
        {
            ExportIndex("Screenshot", ".md");
        }

        private void ExportIndex(string kind, string ext)
        {
            var grid = kind == "File" ? GridFile : GridShot;
            var items = (grid.ItemsSource as IEnumerable<ToolsIndexItem>)?.ToList() ?? new List<ToolsIndexItem>();
            if (items.Count == 0)
            {
                Oops.Oh("当前没有可导出的数据");
                return;
            }
            var title = kind == "File" ? "文件索引" : "截图索引";
            var dialog = new SaveFileDialog
            {
                Filter = ext == ".xlsx" ? "Excel 文件|*.xlsx" : "Markdown 文件|*.md",
                FileName = $"{title}_{DateTime.Now:yyyyMMddHHmmss}{ext}"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var headers = new List<string> { "文件名", "路径", "大小", "修改时间", "类型", "标签", "备注", "收藏" };
            var rows = items.Select(x => new[]
            {
                x.FileName,
                x.FullPath,
                x.SizeText,
                x.ModifiedText,
                x.Extension,
                x.Tags,
                x.Remark,
                x.IsFavorite ? "是" : "否"
            }).ToList();

            try
            {
                if (ext == ".xlsx")
                {
                    GenericTableDoc.ExportExcel(dialog.FileName, title, headers, rows);
                }
                else
                {
                    GenericTableDoc.ExportMarkdown(dialog.FileName, title, headers, rows);
                }
                Oops.Success("导出完成：" + Path.GetFileName(dialog.FileName));
            }
            catch (Exception ex)
            {
                Oops.God("导出失败：" + ex.Message);
            }
        }

        #endregion

        #region 扩展：启动器 / 截图 / 手势 / 互传

        private void BtnOpenLauncher_Click(object sender, RoutedEventArgs e)
        {
            ShowLauncher();
        }

        private void CboLauncherTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressConfigEvents || _config == null)
            {
                return;
            }
            var tag = (CboLauncherTheme.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrEmpty(tag))
            {
                return;
            }
            _config.LauncherTheme = tag;
            Tools3000ConfigService.Save(_config);
            _launcher?.ApplyTheme(tag);
        }

        /// <summary>
        /// 供托盘菜单/单实例唤起调用；未加载时先完成初始化。
        /// </summary>
        public void InvokeExternalAction(string action, string argument = null)
        {
            if (!_loaded)
            {
                UcTools3000_Loaded(this, new RoutedEventArgs());
            }
            HandleModuleAction(action, argument);
        }

        private void ShowLauncher(string initialQuery = null)
        {
            if (_launcher != null && _launcher.IsVisible)
            {
                _launcher.ApplyInitialQuery(initialQuery);
                _launcher.Activate();
                _launcher.SearchBox.Focus();
                return;
            }
            _launcher = new LauncherWindow(_helper, HandleModuleAction, initialQuery);
            _launcher.Closed += (s, e) =>
            {
                if (ReferenceEquals(_launcher, s))
                {
                    _launcher = null;
                }
            };
            var owner = Window.GetWindow(this);
            if (owner != null && owner.IsVisible)
            {
                if (owner.WindowState == WindowState.Minimized)
                {
                    owner.WindowState = WindowState.Normal;
                }
                owner.Activate();
                _launcher.Owner = owner;
            }
            _launcher.Show();
            _launcher.Activate();
            _launcher.SearchBox.Focus();
            TextLauncherStatus.Text = "启动器已打开（Esc 关闭）";
        }

        private void HandleModuleAction(string action)
        {
            HandleModuleAction(action, null);
        }

        private void HandleModuleAction(string action, string argument)
        {
            switch ((action ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "launcher":
                    ShowLauncher(argument);
                    break;
                case "preview":
                    FilePreviewWindow.ShowPreview(Window.GetWindow(this), argument);
                    break;
                case "capture":
                    RunCaptureFlow();
                    break;
                case "clipboard":
                    SelectTab(0);
                    break;
                case "files":
                    SelectTab(1);
                    break;
                case "shot":
                    SelectTab(2);
                    break;
                case "input":
                    SelectTab(3);
                    break;
                case "transfer":
                    SelectTab(7);
                    if (ChkTransferEnabled.IsChecked != true)
                    {
                        ChkTransferEnabled.IsChecked = true;
                    }
                    break;
                case "cleanup":
                    SelectTab(5);
                    break;
                case "gesture":
                    OpenGestureSettings();
                    break;
                case "settings":
                    SelectTab(8);
                    break;
            }
        }

        private void SelectTab(int index)
        {
            if (index >= 0 && index < TabMain.Items.Count)
            {
                TabMain.SelectedIndex = index;
            }
            var window = Window.GetWindow(this);
            if (window == null)
            {
                return;
            }
            if (window is MainWindow mainWindow)
            {
                // 全局热键触发的跳转：确保左侧导航已切到本地助手
                mainWindow.ShowTools3000View();
            }
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }
            window.Activate();
        }

        private void BtnCaptureRegion_Click(object sender, RoutedEventArgs e)
        {
            RunCaptureFlow();
        }

        private void RunCaptureFlow()
        {
            try
            {
                var owner = Window.GetWindow(this);
                var folder = _config != null
                    ? Tools3000ConfigService.ExpandPath(_config.ScreenshotRoot)
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                ScreenCaptureService.RunCaptureFlow(owner, folder);
                TextCaptureStatus.Text = "已打开截图编辑器";
            }
            catch (Exception ex)
            {
                TextCaptureStatus.Text = "截图失败：" + ex.Message;
                Oops.God("截图失败：" + ex.Message);
            }
        }

        private void BtnRecordGif_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var owner = Window.GetWindow(this);
                var folder = _config != null
                    ? Tools3000ConfigService.ExpandPath(_config.ScreenshotRoot)
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                var fps = _config?.GifFps ?? 10;
                var seconds = _config?.GifMaxSeconds ?? 30;
                ScreenCaptureService.RunGifFlow(owner, folder, fps, seconds);
                TextCaptureStatus.Text = $"开始录制 · {fps} fps · 最多 {seconds} 秒";
            }
            catch (Exception ex)
            {
                TextCaptureStatus.Text = "录制失败：" + ex.Message;
                Oops.God("录制失败：" + ex.Message);
            }
        }

        private void UpdateGestureState()
        {
            if (_config == null)
            {
                return;
            }
            var enabled = _config.IsModuleEnabled(Tools3000ConfigService.GestureModule);

            _suppressConfigEvents = true;
            ChkGestureEnabled.IsChecked = enabled;
            ChkModGesture.IsChecked = enabled;
            _suppressConfigEvents = false;

            if (!enabled)
            {
                _gestureMonitor.Stop();
                TextGestureStatus.Text = "手势已关闭";
                return;
            }
            if (_gestureMonitor.Start(out var error))
            {
                var count = _config.Gestures?.Count(x => !string.IsNullOrWhiteSpace(x.Pattern)) ?? 0;
                TextGestureStatus.Text = $"手势已启用 · {count} 条规则";
            }
            else
            {
                TextGestureStatus.Text = error;
            }
        }

        private void ChkGestureEnabled_Checked(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents || _config == null)
            {
                return;
            }
            UpdateModule(Tools3000ConfigService.GestureModule, true,
                _config.GetHotkey(Tools3000ConfigService.GestureModule));
            Tools3000ConfigService.Save(_config);
            UpdateGestureState();
        }

        private void ChkGestureEnabled_Unchecked(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents || _config == null)
            {
                return;
            }
            UpdateModule(Tools3000ConfigService.GestureModule, false,
                _config.GetHotkey(Tools3000ConfigService.GestureModule));
            Tools3000ConfigService.Save(_config);
            UpdateGestureState();
        }

        private void GestureMonitor_GestureDetected(object sender, string pattern)
        {
            if (_config == null || string.IsNullOrWhiteSpace(pattern))
            {
                return;
            }
            var gesture = _config.Gestures?
                .FirstOrDefault(x => string.Equals(x.Pattern, pattern, StringComparison.OrdinalIgnoreCase));
            if (gesture == null)
            {
                return;
            }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TextGestureStatus.Text = $"识别 {pattern} → {gesture.Action}";
                try
                {
                    _gestureExecutor.Execute(gesture);
                }
                catch (Exception ex)
                {
                    Oops.God("手势执行失败：" + ex.Message);
                }
            }), DispatcherPriority.Background);
        }

        private void BtnGestureSettings_Click(object sender, RoutedEventArgs e)
        {
            OpenGestureSettings();
        }

        private void OpenGestureSettings()
        {
            var window = new GestureSettingsWindow(_config, config =>
            {
                _config = config;
                Tools3000ConfigService.Save(config);
                UpdateGestureState();
            });
            var owner = Window.GetWindow(this);
            if (owner != null && owner.IsVisible)
            {
                window.Owner = owner;
            }
            window.ShowDialog();
        }

        private void UpdateTransferState()
        {
            if (_config == null)
            {
                return;
            }
            var enabled = _config.IsModuleEnabled(Tools3000ConfigService.TransferModule);

            _suppressConfigEvents = true;
            ChkTransferEnabled.IsChecked = enabled;
            ChkModTransfer.IsChecked = enabled;
            _suppressConfigEvents = false;

            if (enabled)
            {
                StartTransferServer();
            }
            else
            {
                StopTransferServer(true);
            }
        }

        private void ChkTransferEnabled_Checked(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents || _config == null)
            {
                return;
            }
            UpdateModule(Tools3000ConfigService.TransferModule, true,
                _config.GetHotkey(Tools3000ConfigService.TransferModule));
            Tools3000ConfigService.Save(_config);
            StartTransferServer();
        }

        private void ChkTransferEnabled_Unchecked(object sender, RoutedEventArgs e)
        {
            if (!_loaded || _suppressConfigEvents || _config == null)
            {
                return;
            }
            UpdateModule(Tools3000ConfigService.TransferModule, false,
                _config.GetHotkey(Tools3000ConfigService.TransferModule));
            Tools3000ConfigService.Save(_config);
            StopTransferServer(false);
        }

        private void StartTransferServer()
        {
            if (_config == null)
            {
                return;
            }
            if (_transferServer != null && _transferServer.IsRunning)
            {
                ShowTransferAddress();
                return;
            }
            StopTransferServer(true);

            var server = new LanTransferServer(_config.TransferPort, _config.TransferFolder);
            server.FileReceived += TransferServer_FileReceived;
            if (!server.Start(out var error))
            {
                server.Dispose();
                TextTransferStatus.Text = error;
                TextTransferUrl.Text = "未启动";
                ImgTransferQr.Source = null;
                return;
            }
            _transferServer = server;
            TextTransferStatus.Text = $"运行中 · 端口 {_config.TransferPort}";
            ShowTransferAddress();
        }

        private void ShowTransferAddress()
        {
            if (_transferServer == null)
            {
                return;
            }
            var port = _config?.TransferPort ?? 0;
            var urls = _transferServer.Addresses
                .Select(ip => $"http://{ip}:{port}/t/{_transferServer.Token}/")
                .ToList();
            TextTransferUrl.Text = urls.Count > 0
                ? string.Join(Environment.NewLine, urls)
                : _transferServer.Url;
            ImgTransferQr.Source = BuildQrImage(_transferServer.Url);
        }

        private void StopTransferServer(bool silent)
        {
            if (_transferServer == null)
            {
                if (!silent)
                {
                    TextTransferStatus.Text = "未启动";
                    TextTransferUrl.Text = "未启动";
                    ImgTransferQr.Source = null;
                }
                return;
            }
            try
            {
                _transferServer.FileReceived -= TransferServer_FileReceived;
                _transferServer.Dispose();
            }
            catch
            {
            }
            _transferServer = null;
            TextTransferStatus.Text = "未启动";
            TextTransferUrl.Text = "未启动";
            ImgTransferQr.Source = null;
        }

        private void TransferServer_FileReceived(object sender, string fileName)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TextTransferStatus.Text = $"已收到：{fileName}";
                Oops.Success("收到文件：" + fileName);
            }), DispatcherPriority.Background);
        }

        private void BtnOpenTransferFolder_Click(object sender, RoutedEventArgs e)
        {
            var folder = _config != null
                ? Tools3000ConfigService.ExpandPath(_config.TransferFolder)
                : null;
            if (string.IsNullOrWhiteSpace(folder))
            {
                Oops.Oh("未配置接收目录");
                return;
            }
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }
            Process.Start("explorer.exe", $"\"{folder}\"");
        }

        private void BtnPickTransferFolder_Click(object sender, RoutedEventArgs e)
        {
            var selected = PickFolder();
            if (selected != null)
            {
                TextTransferFolder.Text = selected;
            }
        }

        private static BitmapSource BuildQrImage(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            try
            {
                var options = new QrCodeEncodingOptions
                {
                    Height = 300,
                    Width = 300,
                    CharacterSet = "UTF-8",
                    Margin = 1,
                    PureBarcode = true,
                    ErrorCorrection = ErrorCorrectionLevel.H
                };
                var renderer = new BitmapRenderer();
                var qrOption = new BarQrCodeHelper.QrCodeOptions { Height = 150, Width = 150 };
                var bitmap = BarQrCodeHelper.EncodeBarQrCode(
                    text, BarcodeFormat.QR_CODE, options, renderer, qrOption);
                return ScreenCaptureService.ToBitmapSource(bitmap);
            }
            catch
            {
                return null;
            }
        }

        #endregion

        #region 输入监听

        private void BtnStartInput_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(
                "低级键盘钩子会在本机记录按键并显示在界面中，仅保存在内存，不落盘、不上传。请确认使用场景合规，是否继续？",
                "隐私提示", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }
            if (_keyboardHook.Start(out var error))
            {
                BtnStartInput.IsEnabled = false;
                BtnStopInput.IsEnabled = true;
                TextInputStatus.Text = "监听中（仅内存）";
            }
            else
            {
                Oops.God(error);
            }
        }

        private void BtnStopInput_Click(object sender, RoutedEventArgs e)
        {
            _keyboardHook.Stop();
            BtnStartInput.IsEnabled = true;
            BtnStopInput.IsEnabled = false;
            TextInputStatus.Text = "已停止";
        }

        private void BtnClearInput_Click(object sender, RoutedEventArgs e)
        {
            _inputRows.Clear();
            TextInputStatus.Text = _keyboardHook.IsRunning ? "监听中（仅内存）" : "已清空";
        }

        private void KeyboardHook_KeyCaptured(object sender, KeyCapturedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _inputRows.Add(e);
                while (_inputRows.Count > 2000)
                {
                    _inputRows.RemoveAt(0);
                }
                TextInputStatus.Text = $"监听中（仅内存） · 已记录 {_inputRows.Count} 次按键";
            }), DispatcherPriority.Background);
        }

        #endregion

        #region 目录选择与工具方法

        private void BtnPickFileRoot_Click(object sender, RoutedEventArgs e)
        {
            var selected = PickFolder();
            if (selected != null)
            {
                TextFileRoot.Text = selected;
            }
        }

        private void BtnPickShotRoot_Click(object sender, RoutedEventArgs e)
        {
            var selected = PickFolder();
            if (selected != null)
            {
                TextShotRoot.Text = selected;
            }
        }

        private void BtnPickCfgFileRoot_Click(object sender, RoutedEventArgs e)
        {
            var selected = PickFolder();
            if (selected != null)
            {
                TextCfgFileRoot.Text = selected;
            }
        }

        private void BtnPickCfgShotRoot_Click(object sender, RoutedEventArgs e)
        {
            var selected = PickFolder();
            if (selected != null)
            {
                TextCfgShotRoot.Text = selected;
            }
        }

        private static string PickFolder()
        {
            var dialog = new CommonOpenFileDialog { IsFolderPicker = true };
            return dialog.ShowDialog() == CommonFileDialogResult.Ok ? dialog.FileName : null;
        }

        private static bool Contains(string source, string keyword)
        {
            return !string.IsNullOrEmpty(source) &&
                   source.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static IEnumerable<List<T>> Chunk<T>(List<T> source, int size)
        {
            for (var i = 0; i < source.Count; i += size)
            {
                yield return source.GetRange(i, Math.Min(size, source.Count - i));
            }
        }

        #endregion
    }
}
