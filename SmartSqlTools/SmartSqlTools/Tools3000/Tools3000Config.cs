using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// Tools3000 模块配置（模块开关 / 热键 / 本地路径）
    /// </summary>
    public class ToolsModuleConfig
    {
        public string Name { get; set; }
        public bool Enabled { get; set; }
        public string Hotkey { get; set; }

        public ToolsModuleConfig Clone()
        {
            return new ToolsModuleConfig { Name = Name, Enabled = Enabled, Hotkey = Hotkey };
        }
    }

    /// <summary>
    /// 鼠标手势配置：方向序列 -> 动作 / 参数 / 本机脚本。
    /// </summary>
    public class GestureConfig : System.ComponentModel.INotifyPropertyChanged
    {
        private string _pattern = string.Empty;
        private string _action = string.Empty;
        private string _argument = string.Empty;
        private string _script = string.Empty;

        public string Pattern
        {
            get => _pattern;
            set { if (_pattern != value) { _pattern = value; OnPropertyChanged(); } }
        }

        public string Action
        {
            get => _action;
            set { if (_action != value) { _action = value; OnPropertyChanged(); } }
        }

        public string Argument
        {
            get => _argument;
            set { if (_argument != value) { _argument = value; OnPropertyChanged(); } }
        }

        public string Script
        {
            get => _script;
            set { if (_script != value) { _script = value; OnPropertyChanged(); } }
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string name = null)
        {
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
        }

        public GestureConfig Clone()
        {
            return new GestureConfig
            {
                Pattern = Pattern,
                Action = Action,
                Argument = Argument,
                Script = Script
            };
        }
    }

    /// <summary>
    /// Tools3000Config.xml 映射
    /// </summary>
    public class Tools3000Config
    {
        public string LocalDbPath { get; set; }
        public string FileIndexRoot { get; set; }
        public string ScreenshotRoot { get; set; }
        public bool UseMft { get; set; }
        public int MaxClipboardItems { get; set; }
        public bool ContentIndexEnabled { get; set; }
        public int ContentIndexMaxFiles { get; set; }
        public int ContentMaxFileKb { get; set; }
        public int GifFps { get; set; }
        public int GifMaxSeconds { get; set; }
        public int TransferPort { get; set; }
        public string TransferFolder { get; set; }
        public string DownloadFolder { get; set; }
        public bool DownloadClipboardCapture { get; set; }
        public bool DownloadAutoStart { get; set; }
        public int RemotePort { get; set; }
        public string RemotePsk { get; set; }
        public bool RemoteRequireApproval { get; set; }

        // 远程控制：可信设备免审批、局域网发现与 KVM 直控（参考 Oink 的配对后直控）
        public bool RemoteAutoApproveTrusted { get; set; } = true;
        public int RemoteDiscoveryPort { get; set; } = 18767;
        public bool RemoteKvmEdgeEnabled { get; set; } = true;

        // 资源管理器右键菜单（参考 PowerToys 的 Shell 扩展注册）
        public bool ShellIntegrationEnabled { get; set; }
        public bool ShellPreviewVerbEnabled { get; set; }

        public string LauncherTheme { get; set; } = "System";

        // 启动与托盘（参考 Flow Launcher 的 StartupManager / NotifyIcon 行为）
        public bool StartWithWindows { get; set; }
        public bool StartMinimized { get; set; }
        public bool MinimizeToTray { get; set; } = true;
        public bool CloseToTray { get; set; }
        public bool ShowTrayIcon { get; set; } = true;

        // 文件索引（Everything 式全盘搜索）
        public bool IndexAllDrives { get; set; }
        public bool AutoIndexOnStartup { get; set; } = true;
        public int AutoIndexHours { get; set; } = 6;
        public DateTime LastIndexTime { get; set; }

        public List<ToolsModuleConfig> Modules { get; set; } = new List<ToolsModuleConfig>();
        public List<GestureConfig> Gestures { get; set; } = new List<GestureConfig>();

        public ToolsModuleConfig GetModule(string name)
        {
            return Modules.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        public bool IsModuleEnabled(string name)
        {
            var module = GetModule(name);
            return module != null && module.Enabled;
        }

        public string GetHotkey(string name)
        {
            var module = GetModule(name);
            return module?.Hotkey ?? string.Empty;
        }

        public Tools3000Config Clone()
        {
            return new Tools3000Config
            {
                LocalDbPath = LocalDbPath,
                FileIndexRoot = FileIndexRoot,
                ScreenshotRoot = ScreenshotRoot,
                UseMft = UseMft,
                MaxClipboardItems = MaxClipboardItems,
                ContentIndexEnabled = ContentIndexEnabled,
                ContentIndexMaxFiles = ContentIndexMaxFiles,
                ContentMaxFileKb = ContentMaxFileKb,
                GifFps = GifFps,
                GifMaxSeconds = GifMaxSeconds,
                TransferPort = TransferPort,
                TransferFolder = TransferFolder,
                DownloadFolder = DownloadFolder,
                DownloadClipboardCapture = DownloadClipboardCapture,
                DownloadAutoStart = DownloadAutoStart,
                RemotePort = RemotePort,
                RemotePsk = RemotePsk,
                RemoteRequireApproval = RemoteRequireApproval,
                RemoteAutoApproveTrusted = RemoteAutoApproveTrusted,
                RemoteDiscoveryPort = RemoteDiscoveryPort,
                RemoteKvmEdgeEnabled = RemoteKvmEdgeEnabled,
                ShellIntegrationEnabled = ShellIntegrationEnabled,
                ShellPreviewVerbEnabled = ShellPreviewVerbEnabled,
                LauncherTheme = LauncherTheme,
                StartWithWindows = StartWithWindows,
                StartMinimized = StartMinimized,
                MinimizeToTray = MinimizeToTray,
                CloseToTray = CloseToTray,
                ShowTrayIcon = ShowTrayIcon,
                IndexAllDrives = IndexAllDrives,
                AutoIndexOnStartup = AutoIndexOnStartup,
                AutoIndexHours = AutoIndexHours,
                LastIndexTime = LastIndexTime,
                Modules = Modules.Select(x => x.Clone()).ToList(),
                Gestures = Gestures.Select(x => x.Clone()).ToList()
            };
        }
    }

    /// <summary>
    /// XML 配置加载 / 保存。优先使用程序目录，目录不可写时回落到 %APPDATA%\SmartSQL。
    /// </summary>
    public static class Tools3000ConfigService
    {
        public const string ClipboardModule = "ClipboardHistory";
        public const string FileIndexModule = "FileIndex";
        public const string ScreenshotModule = "ScreenshotIndex";
        public const string InputMonitorModule = "InputMonitor";
        public const string LauncherModule = "Launcher";
        public const string CaptureModule = "ScreenCapture";
        public const string GestureModule = "MouseGesture";
        public const string TransferModule = "LanTransfer";

        private static readonly object SyncRoot = new object();
        private static string _configPath;
        private static string _legacyConfigPath;

        /// <summary>
        /// 设置结构版本。参考 PowerToys SettingsUtils：版本号 + 迁移链 + 备份。
        /// 0/1 = 旧 XML 或无版本 JSON，2 = 远程信任 / Shell 菜单 / 主题。
        /// </summary>
        public const int CurrentSchemaVersion = 2;

        private static readonly JsonSerializerSettings SerializerSettings = new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            NullValueHandling = NullValueHandling.Ignore,
            DateParseHandling = DateParseHandling.DateTime
        };

        public static string ConfigPath
        {
            get
            {
                if (_configPath == null)
                {
                    lock (SyncRoot)
                    {
                        if (_configPath == null)
                        {
                            _configPath = ResolveConfigPath();
                        }
                    }
                }
                return _configPath;
            }
        }

        /// <summary>
        /// 旧版 XML 配置路径，仅用于首次启动迁移。
        /// </summary>
        public static string LegacyConfigPath
        {
            get
            {
                if (_legacyConfigPath == null)
                {
                    lock (SyncRoot)
                    {
                        if (_legacyConfigPath == null)
                        {
                            _legacyConfigPath = ResolveLegacyPath(ConfigPath);
                        }
                    }
                }
                return _legacyConfigPath;
            }
        }

        private static string ResolveConfigPath()
        {
            var exeDir = AppDomain.CurrentDomain.BaseDirectory;
            var exeJson = Path.Combine(exeDir, "Tools3000Config.json");
            if (File.Exists(exeJson))
            {
                return exeJson;
            }
            try
            {
                // 检查程序目录写权限；只读目录下即使有旧 XML 也要迁移到 APPDATA。
                var probe = Path.Combine(exeDir, ".tools3000.write.test");
                File.WriteAllText(probe, "1", Encoding.UTF8);
                File.Delete(probe);
                return exeJson;
            }
            catch
            {
                var fallbackDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SmartSQL");
                if (!Directory.Exists(fallbackDir))
                {
                    Directory.CreateDirectory(fallbackDir);
                }
                return Path.Combine(fallbackDir, "Tools3000Config.json");
            }
        }

        private static string ResolveLegacyPath(string jsonPath)
        {
            var candidates = new[]
            {
                Path.Combine(Path.GetDirectoryName(jsonPath) ?? string.Empty, "Tools3000Config.xml"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools3000Config.xml"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SmartSQL", "Tools3000Config.xml")
            };
            return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
        }

        public static Tools3000Config Load()
        {
            lock (SyncRoot)
            {
                var config = TryLoadJson(ConfigPath);
                if (config != null)
                {
                    return config;
                }

                // XML -> JSON 一次性迁移：保留原 XML 不删除，方便回退。
                try
                {
                    var legacy = LegacyConfigPath;
                    if (File.Exists(legacy))
                    {
                        config = LoadXml(legacy);
                        EnsureDefaults(config);
                        Save(config);
                        return config;
                    }
                }
                catch
                {
                    // 迁移失败时继续使用默认配置，避免工具无法打开
                }

                config = CreateDefault();
                try
                {
                    Save(config);
                }
                catch
                {
                }
                return config;
            }
        }

        private static Tools3000Config TryLoadJson(string path)
        {
            if (File.Exists(path))
            {
                try
                {
                    return LoadJson(path);
                }
                catch
                {
                }
            }
            var backup = path + ".bak";
            if (File.Exists(backup))
            {
                try
                {
                    return LoadJson(backup);
                }
                catch
                {
                }
            }
            return null;
        }

        private static Tools3000Config LoadJson(string path)
        {
            var root = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
            var version = root.Value<int?>("SchemaVersion") ?? 0;
            Migrate(root, version);
            var settings = root["Settings"] as JObject ?? root;
            var serializer = JsonSerializer.Create(SerializerSettings);
            var config = settings.ToObject<Tools3000Config>(serializer);
            if (config == null)
            {
                throw new InvalidDataException("配置文件为空");
            }
            EnsureDefaults(config);
            return config;
        }

        /// <summary>
        /// 版本迁移链。新增字段用 SetDefault 补齐，后续版本在此追加分支即可。
        /// </summary>
        private static void Migrate(JObject root, int version)
        {
            var settings = root["Settings"] as JObject ?? root;
            if (version < 2)
            {
                SetDefault(settings, "RemoteAutoApproveTrusted", true);
                SetDefault(settings, "RemoteDiscoveryPort", 18767);
                SetDefault(settings, "RemoteKvmEdgeEnabled", true);
                SetDefault(settings, "ShellIntegrationEnabled", false);
                SetDefault(settings, "ShellPreviewVerbEnabled", false);
            }
            root["SchemaVersion"] = CurrentSchemaVersion;
        }

        private static void SetDefault(JObject settings, string name, JToken value)
        {
            if (settings[name] == null || settings[name].Type == JTokenType.Null)
            {
                settings[name] = value;
            }
        }

        private static void EnsureDefaults(Tools3000Config config)
        {
            var defaults = CreateDefault();
            if (config.Modules == null)
            {
                config.Modules = new List<ToolsModuleConfig>();
            }
            foreach (var module in defaults.Modules)
            {
                if (config.GetModule(module.Name) == null)
                {
                    config.Modules.Add(module);
                }
            }
            if (config.Gestures == null || config.Gestures.Count == 0)
            {
                config.Gestures = defaults.Gestures;
            }
            if (string.IsNullOrWhiteSpace(config.RemotePsk))
            {
                config.RemotePsk = defaults.RemotePsk;
            }
            if (config.RemotePort < 1024 || config.RemotePort > 65535)
            {
                config.RemotePort = defaults.RemotePort;
            }
            if (config.RemoteDiscoveryPort < 1024 || config.RemoteDiscoveryPort > 65535)
            {
                config.RemoteDiscoveryPort = defaults.RemoteDiscoveryPort;
            }
            if (config.AutoIndexHours < 1)
            {
                config.AutoIndexHours = defaults.AutoIndexHours;
            }
            if (string.IsNullOrWhiteSpace(config.LauncherTheme))
            {
                config.LauncherTheme = defaults.LauncherTheme;
            }
        }

        public static void Save(Tools3000Config config)
        {
            if (config == null)
            {
                return;
            }
            lock (SyncRoot)
            {
                var serializer = JsonSerializer.Create(SerializerSettings);
                var root = new JObject
                {
                    ["SchemaVersion"] = CurrentSchemaVersion,
                    ["Settings"] = JObject.FromObject(config, serializer)
                };
                var dir = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                WriteAtomic(ConfigPath, root.ToString(Formatting.Indented));
            }
        }

        /// <summary>
        /// 先写临时文件再替换，并保留 .bak，避免掉电/崩溃写坏设置。
        /// </summary>
        private static void WriteAtomic(string path, string content)
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            if (!File.Exists(path))
            {
                File.Move(temp, path);
                return;
            }
            var backup = path + ".bak";
            try
            {
                File.Replace(temp, path, backup, true);
            }
            catch
            {
                try
                {
                    File.Copy(path, backup, true);
                }
                catch
                {
                }
                try
                {
                    File.Delete(path);
                }
                catch
                {
                }
                File.Move(temp, path);
            }
        }

        private static Tools3000Config LoadXml(string path)
        {
            var config = CreateDefault();
            var doc = XDocument.Load(path);
            var root = doc.Root;
            if (root == null)
            {
                return config;
            }

            config.LocalDbPath = ReadString(root, "LocalDbPath", config.LocalDbPath);
            config.FileIndexRoot = ReadString(root, "FileIndexRoot", config.FileIndexRoot);
            config.ScreenshotRoot = ReadString(root, "ScreenshotRoot", config.ScreenshotRoot);
            config.UseMft = ReadBool(root, "UseMft", config.UseMft);
            config.MaxClipboardItems = ReadInt(root, "MaxClipboardItems", config.MaxClipboardItems);
            config.ContentIndexEnabled = ReadBool(root, "ContentIndexEnabled", config.ContentIndexEnabled);
            config.ContentIndexMaxFiles = ReadInt(root, "ContentIndexMaxFiles", config.ContentIndexMaxFiles);
            config.ContentMaxFileKb = ReadInt(root, "ContentMaxFileKb", config.ContentMaxFileKb);
            config.GifFps = ReadInt(root, "GifFps", config.GifFps);
            config.GifMaxSeconds = ReadInt(root, "GifMaxSeconds", config.GifMaxSeconds);
            config.TransferPort = ReadInt(root, "TransferPort", config.TransferPort);
            config.TransferFolder = ReadString(root, "TransferFolder", config.TransferFolder);
            config.DownloadFolder = ReadString(root, "DownloadFolder", config.DownloadFolder);
            config.DownloadClipboardCapture = ReadBool(root, "DownloadClipboardCapture", config.DownloadClipboardCapture);
            config.DownloadAutoStart = ReadBool(root, "DownloadAutoStart", config.DownloadAutoStart);
            config.RemotePort = ReadInt(root, "RemotePort", config.RemotePort);
            config.RemotePsk = ReadString(root, "RemotePsk", config.RemotePsk);
            config.RemoteRequireApproval = ReadBool(root, "RemoteRequireApproval", config.RemoteRequireApproval);
            config.RemoteAutoApproveTrusted = ReadBool(root, "RemoteAutoApproveTrusted", config.RemoteAutoApproveTrusted);
            config.RemoteDiscoveryPort = ReadInt(root, "RemoteDiscoveryPort", config.RemoteDiscoveryPort);
            config.RemoteKvmEdgeEnabled = ReadBool(root, "RemoteKvmEdgeEnabled", config.RemoteKvmEdgeEnabled);
            config.ShellIntegrationEnabled = ReadBool(root, "ShellIntegrationEnabled", config.ShellIntegrationEnabled);
            config.ShellPreviewVerbEnabled = ReadBool(root, "ShellPreviewVerbEnabled", config.ShellPreviewVerbEnabled);
            config.LauncherTheme = ReadString(root, "LauncherTheme", config.LauncherTheme);
            config.StartWithWindows = ReadBool(root, "StartWithWindows", config.StartWithWindows);
            config.StartMinimized = ReadBool(root, "StartMinimized", config.StartMinimized);
            config.MinimizeToTray = ReadBool(root, "MinimizeToTray", config.MinimizeToTray);
            config.CloseToTray = ReadBool(root, "CloseToTray", config.CloseToTray);
            config.ShowTrayIcon = ReadBool(root, "ShowTrayIcon", config.ShowTrayIcon);
            config.IndexAllDrives = ReadBool(root, "IndexAllDrives", config.IndexAllDrives);
            config.AutoIndexOnStartup = ReadBool(root, "AutoIndexOnStartup", config.AutoIndexOnStartup);
            config.AutoIndexHours = ReadInt(root, "AutoIndexHours", config.AutoIndexHours);
            config.LastIndexTime = ReadDate(root, "LastIndexTime", config.LastIndexTime);

            var gestureRoot = root.Element("Gestures");
            if (gestureRoot != null)
            {
                config.Gestures.Clear();
                foreach (var element in gestureRoot.Elements("Gesture"))
                {
                    config.Gestures.Add(new GestureConfig
                    {
                        Pattern = ((string)element.Attribute("Pattern") ?? string.Empty).Trim().ToUpperInvariant(),
                        Action = ((string)element.Attribute("Action") ?? string.Empty).Trim(),
                        Argument = (string)element.Attribute("Argument") ?? string.Empty,
                        Script = element.Value ?? string.Empty
                    });
                }
            }

            var moduleRoot = root.Element("Modules");
            if (moduleRoot != null)
            {
                foreach (var element in moduleRoot.Elements("Module"))
                {
                    var name = (string)element.Attribute("Name");
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }
                    var module = config.GetModule(name);
                    if (module == null)
                    {
                        module = new ToolsModuleConfig { Name = name, Enabled = false, Hotkey = string.Empty };
                        config.Modules.Add(module);
                    }
                    module.Enabled = ReadBool(element, "Enabled", module.Enabled, "Enabled");
                    module.Hotkey = (string)element.Attribute("Hotkey") ?? module.Hotkey ?? string.Empty;
                }
            }
            return config;
        }

        public static Tools3000Config CreateDefault()
        {
            return new Tools3000Config
            {
                LocalDbPath = @"%APPDATA%\SmartSQL\SmartSQL.db",
                FileIndexRoot = @"%USERPROFILE%\Documents",
                ScreenshotRoot = @"%USERPROFILE%\Pictures\Screenshots",
                UseMft = true,
                MaxClipboardItems = 500,
                ContentIndexEnabled = true,
                ContentIndexMaxFiles = 5000,
                ContentMaxFileKb = 512,
                GifFps = 10,
                GifMaxSeconds = 30,
                TransferPort = 18765,
                TransferFolder = @"%USERPROFILE%\Downloads\SmartSQL传送",
                DownloadFolder = @"%USERPROFILE%\Downloads\SmartSqlTools下载",
                DownloadClipboardCapture = true,
                DownloadAutoStart = false,
                RemotePort = 18766,
                RemotePsk = "SmartSqlTools",
                RemoteRequireApproval = true,
                LauncherTheme = "System",
                StartWithWindows = false,
                StartMinimized = false,
                MinimizeToTray = true,
                CloseToTray = false,
                ShowTrayIcon = true,
                IndexAllDrives = false,
                AutoIndexOnStartup = true,
                AutoIndexHours = 6,
                LastIndexTime = default(DateTime),
                Modules = new List<ToolsModuleConfig>
                {
                    new ToolsModuleConfig { Name = ClipboardModule, Enabled = true, Hotkey = "Ctrl+Alt+C" },
                    new ToolsModuleConfig { Name = FileIndexModule, Enabled = true, Hotkey = "Ctrl+Alt+F" },
                    new ToolsModuleConfig { Name = ScreenshotModule, Enabled = true, Hotkey = "Ctrl+Alt+S" },
                    new ToolsModuleConfig { Name = InputMonitorModule, Enabled = false, Hotkey = string.Empty },
                    new ToolsModuleConfig { Name = LauncherModule, Enabled = true, Hotkey = "Ctrl+Alt+Space" },
                    new ToolsModuleConfig { Name = CaptureModule, Enabled = true, Hotkey = "Ctrl+Alt+A" },
                    new ToolsModuleConfig { Name = GestureModule, Enabled = false, Hotkey = string.Empty },
                    new ToolsModuleConfig { Name = TransferModule, Enabled = false, Hotkey = string.Empty }
                },
                Gestures = new List<GestureConfig>
                {
                    new GestureConfig { Pattern = "U", Action = "Launcher" },
                    new GestureConfig { Pattern = "D", Action = "Screenshot" },
                    new GestureConfig { Pattern = "L", Action = "Back" },
                    new GestureConfig { Pattern = "R", Action = "Forward" }
                }
            };
        }

        /// <summary>
        /// 展开 %USERPROFILE% 等环境变量；空值返回空串。
        /// </summary>
        public static string ExpandPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }
            return Environment.ExpandEnvironmentVariables(path.Trim());
        }

        private static string ReadString(XElement parent, string name, string defaultValue)
        {
            var element = parent.Element(name);
            return element == null ? defaultValue : element.Value.Trim();
        }

        private static bool ReadBool(XElement parent, string name, bool defaultValue, string attributeName = null)
        {
            if (!string.IsNullOrEmpty(attributeName))
            {
                var attr = parent.Attribute(attributeName);
                if (attr != null && bool.TryParse(attr.Value, out var attrValue))
                {
                    return attrValue;
                }
            }
            var element = parent.Element(name);
            if (element != null && bool.TryParse(element.Value.Trim(), out var value))
            {
                return value;
            }
            return defaultValue;
        }

        private static int ReadInt(XElement parent, string name, int defaultValue)
        {
            var element = parent.Element(name);
            if (element != null && int.TryParse(element.Value.Trim(), out var value))
            {
                return value;
            }
            return defaultValue;
        }

        private static DateTime ReadDate(XElement parent, string name, DateTime defaultValue)
        {
            var element = parent.Element(name);
            if (element != null && DateTime.TryParse(element.Value.Trim(), out var value))
            {
                return value;
            }
            return defaultValue;
        }
    }
}
