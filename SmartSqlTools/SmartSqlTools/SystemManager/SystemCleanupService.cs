using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Newtonsoft.Json;
using SmartSqlTools.Tools3000.Cleanup;

namespace SmartSqlTools.SystemManager
{
    /// <summary>
    /// 隐私开关：每个开关对应一组注册表值。启用时先记下原值（账本），关闭时原样恢复。
    /// 只处理 HKCU 与 HKLM；需要管理员的项目会在失败时明确说明。
    /// </summary>
    public static class PrivacyInventory
    {
        private sealed class LedgerEntry
        {
            public bool HadValue { get; set; }
            public string Value { get; set; }
            public int Kind { get; set; }
        }

        private static readonly object LedgerLock = new object();

        private static string LedgerPath
        {
            get { return Path.Combine(IntegrityService.DataDirectory, "PrivacyLedger.json"); }
        }

        public static List<PrivacyToggle> Scan()
        {
            var list = new List<PrivacyToggle>();

            list.Add(Toggle("telemetry", "关闭 Windows 遥测", "限制诊断数据上传（专业版/企业版生效）。",
                "系统", true,
                Value("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0,
                    RegistryValueKind.DWord)));

            list.Add(Toggle("activity", "关闭活动历史", "不记录、不上传此设备上的活动历史。", "系统", true,
                Value("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0,
                    RegistryValueKind.DWord),
                Value("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0,
                    RegistryValueKind.DWord),
                Value("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0,
                    RegistryValueKind.DWord)));

            list.Add(Toggle("advertising", "关闭广告 ID", "应用不能再使用广告 ID 做个性化推荐。", "广告", false,
                Value("HKCU", @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0,
                    RegistryValueKind.DWord)));

            list.Add(Toggle("location", "关闭位置访问", "全局拒绝应用访问精确位置。", "设备", true,
                Value("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location",
                    "Value", "Deny", RegistryValueKind.String),
                Value("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location",
                    "Value", "Deny", RegistryValueKind.String)));

            list.Add(Toggle("webcam", "关闭相机访问", "全局拒绝应用使用相机。", "设备", true,
                Value("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam",
                    "Value", "Deny", RegistryValueKind.String),
                Value("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam",
                    "Value", "Deny", RegistryValueKind.String)));

            list.Add(Toggle("microphone", "关闭麦克风访问", "全局拒绝应用使用麦克风。", "设备", true,
                Value("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone",
                    "Value", "Deny", RegistryValueKind.String),
                Value("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone",
                    "Value", "Deny", RegistryValueKind.String)));

            list.Add(Toggle("cortana", "关闭 Cortana", "通过策略关闭 Cortana 与云搜索建议。", "搜索", true,
                Value("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\Windows Search", "AllowCortana", 0,
                    RegistryValueKind.DWord),
                Value("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\Windows Search", "AllowCloudSearch", 0,
                    RegistryValueKind.DWord)));

            list.Add(Toggle("iris", "关闭开始菜单推荐", "不再根据使用习惯推荐应用和内容。", "开始菜单", false,
                Value("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                    "Start_IrisRecommendations", 0, RegistryValueKind.DWord)));

            list.Add(Toggle("lockscreen", "关闭锁屏广告", "锁屏不再显示 Windows 聚焦推广内容。", "锁屏", false,
                Value("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    "RotatingLockScreenOverlayEnabled", 0, RegistryValueKind.DWord),
                Value("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    "SubscribedContent-338387Enabled", 0, RegistryValueKind.DWord)));

            list.Add(Toggle("suggestions", "关闭建议内容", "关闭设置、开始菜单中的建议与促销内容。", "广告", false,
                Value("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    "SubscribedContent-338393Enabled", 0, RegistryValueKind.DWord),
                Value("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    "SubscribedContent-353694Enabled", 0, RegistryValueKind.DWord),
                Value("HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    "SubscribedContent-353696Enabled", 0, RegistryValueKind.DWord)));

            list.Add(Toggle("input", "关闭输入个性化", "不收集输入习惯用于个性化建议。", "输入", false,
                Value("HKCU", @"Software\Microsoft\InputPersonalization",
                    "RestrictImplicitTextCollection", 1, RegistryValueKind.DWord),
                Value("HKCU", @"Software\Microsoft\InputPersonalization",
                    "RestrictImplicitInkCollection", 1, RegistryValueKind.DWord),
                Value("HKCU", @"Software\Microsoft\Input\TIPC", "Enabled", 0, RegistryValueKind.DWord)));

            list.Add(Toggle("wer", "关闭错误报告", "程序崩溃时不再向 Microsoft 发送错误报告。", "系统", true,
                Value("HKLM", @"SOFTWARE\Microsoft\Windows\Windows Error Reporting", "Disabled", 1,
                    RegistryValueKind.DWord)));

            foreach (var toggle in list)
            {
                RefreshState(toggle);
            }
            return list;
        }

        private static PrivacyValue Value(string hive, string path, string name, object protectedValue,
            RegistryValueKind kind)
        {
            return new PrivacyValue
            {
                Hive = hive,
                Path = path,
                Name = name,
                ProtectedValue = protectedValue,
                Kind = kind
            };
        }

        private static PrivacyToggle Toggle(string id, string name, string description, string category,
            bool needsAdmin, params PrivacyValue[] values)
        {
            var toggle = new PrivacyToggle
            {
                Id = id,
                Name = name,
                Description = description,
                Category = category,
                NeedsAdmin = needsAdmin,
                IsEnabled = false,
                StateText = "未保护"
            };
            if (values != null) toggle.Values.AddRange(values);
            return toggle;
        }

        private static void RefreshState(PrivacyToggle toggle)
        {
            var protectedCount = 0;
            foreach (var value in toggle.Values)
            {
                if (Matches(ReadCurrent(value), value.ProtectedValue)) protectedCount++;
            }
            toggle.IsEnabled = toggle.Values.Count > 0 && protectedCount == toggle.Values.Count;
            toggle.StateText = toggle.IsEnabled ? "已保护" : "未保护";
        }

        private static object ReadCurrent(PrivacyValue value)
        {
            return RegistryUtil.ReadValue(value.Hive, value.Path, value.Name);
        }

        private static bool Matches(object current, object expected)
        {
            if (current == null || expected == null) return false;
            try
            {
                if (expected is int && current is int) return (int)current == (int)expected;
                return string.Equals(Convert.ToString(current), Convert.ToString(expected),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static bool Set(PrivacyToggle toggle, bool protect, out string error)
        {
            error = string.Empty;
            if (toggle == null) { error = "没有选择隐私开关。"; return false; }

            var ledger = LoadLedger();
            var failures = new List<string>();
            foreach (var value in toggle.Values)
            {
                var key = LedgerKey(value);
                try
                {
                    if (protect)
                    {
                        var current = ReadCurrent(value);
                        if (!ledger.ContainsKey(key) && !Matches(current, value.ProtectedValue))
                        {
                            ledger[key] = new LedgerEntry
                            {
                                HadValue = current != null,
                                Value = current == null ? null : Convert.ToString(current),
                                Kind = (int)RegistryUtil.GetValueKind(value.Hive, value.Path, value.Name,
                                    value.Kind)
                            };
                        }
                        if (!WriteValue(value, value.ProtectedValue, value.Kind))
                        {
                            failures.Add(value.Hive + "\\" + value.Path + "\\" + value.Name);
                        }
                    }
                    else
                    {
                        LedgerEntry prior;
                        if (ledger.TryGetValue(key, out prior))
                        {
                            if (prior.HadValue)
                            {
                                WriteValue(value, prior.Value, (RegistryValueKind)prior.Kind);
                            }
                            else
                            {
                                RegistryUtil.DeleteValue(value.Hive, value.Path, value.Name);
                            }
                            ledger.Remove(key);
                        }
                        else if (Matches(ReadCurrent(value), value.ProtectedValue))
                        {
                            // 没有账本（例如此项本来就是这个值）：删除该值，回到 Windows 默认行为。
                            RegistryUtil.DeleteValue(value.Hive, value.Path, value.Name);
                        }
                    }
                }
                catch (Exception ex)
                {
                    failures.Add(value.Name + "：" + ex.Message);
                }
            }
            SaveLedger(ledger);
            RefreshState(toggle);
            RegistryUtil.BroadcastSettingChange();

            if (failures.Count > 0)
            {
                error = "部分项目没有写入（通常需要管理员权限）：" + string.Join("；", failures.Take(4));
                return false;
            }
            if (protect && !toggle.IsEnabled)
            {
                error = "值已写入，但系统没有接受（可能被组策略覆盖）。";
                return false;
            }
            return true;
        }

        private static bool WriteValue(PrivacyValue value, object content, RegistryValueKind kind)
        {
            if (content == null) return false;
            object converted = content;
            if (kind == RegistryValueKind.DWord)
            {
                converted = Convert.ToInt32(content);
            }
            else if (kind == RegistryValueKind.QWord)
            {
                converted = Convert.ToInt64(content);
            }
            else if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString)
            {
                converted = Convert.ToString(content);
            }
            return RegistryUtil.WriteValue(value.Hive, value.Path, value.Name, converted, kind);
        }

        private static string LedgerKey(PrivacyValue value)
        {
            return value.Hive + "|" + value.Path + "|" + value.Name;
        }

        private static Dictionary<string, LedgerEntry> LoadLedger()
        {
            lock (LedgerLock)
            {
                try
                {
                    if (File.Exists(LedgerPath))
                    {
                        var text = File.ReadAllText(LedgerPath);
                        var ledger = JsonConvert.DeserializeObject<Dictionary<string, LedgerEntry>>(text);
                        if (ledger != null) return ledger;
                    }
                }
                catch
                {
                }
                return new Dictionary<string, LedgerEntry>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private static void SaveLedger(Dictionary<string, LedgerEntry> ledger)
        {
            lock (LedgerLock)
            {
                try
                {
                    Directory.CreateDirectory(IntegrityService.DataDirectory);
                    var json = JsonConvert.SerializeObject(ledger, Formatting.Indented);
                    var tmp = LedgerPath + ".tmp";
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    if (File.Exists(LedgerPath)) File.Delete(LedgerPath);
                    File.Move(tmp, LedgerPath);
                }
                catch
                {
                }
            }
        }
    }

    /// <summary>
    /// 浏览器缓存/Cookie/历史清单。只清理本机已知浏览器配置目录，路径在删除前会再次校验。
    /// </summary>
    public static class BrowserCleaner
    {
        private sealed class Candidate
        {
            public string Browser;
            public string Profile;
            public string Category;
            public string Description;
            public string Path;
            public bool Sensitive;
        }

        private static readonly string[] ChromiumBrowsers =
        {
            "Google Chrome", "Microsoft Edge", "Brave", "Vivaldi", "360Chrome", "QQBrowser"
        };

        public static List<BrowserCleanupItem> Scan()
        {
            var candidates = new List<Candidate>();
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            AddChromium(candidates, "Google Chrome", Path.Combine(local, @"Google\Chrome\User Data"));
            AddChromium(candidates, "Microsoft Edge", Path.Combine(local, @"Microsoft\Edge\User Data"));
            AddChromium(candidates, "Brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"));
            AddChromium(candidates, "Vivaldi", Path.Combine(local, @"Vivaldi\User Data"));
            AddChromium(candidates, "360 极速浏览器", Path.Combine(local, @"360Chrome\Chrome\User Data"));
            AddChromium(candidates, "QQ 浏览器", Path.Combine(local, @"Tencent\QQBrowser\User Data"));
            AddFirefox(candidates, Path.Combine(roaming, @"Mozilla\Firefox\Profiles"));

            var list = new List<BrowserCleanupItem>();
            foreach (var group in candidates.GroupBy(c => c.Browser + "|" + c.Profile + "|" + c.Category))
            {
                var first = group.First();
                var item = new BrowserCleanupItem
                {
                    Browser = first.Browser,
                    Profile = first.Profile,
                    Category = first.Category,
                    Description = first.Description,
                    Sensitive = first.Sensitive,
                    Selected = !first.Sensitive
                };
                foreach (var candidate in group)
                {
                    if (!item.Paths.Contains(candidate.Path)) item.Paths.Add(candidate.Path);
                }
                long bytes;
                int files;
                Measure(item.Paths, out bytes, out files);
                item.Bytes = bytes;
                item.Files = files;
                item.SizeText = SystemManagerFormat.Bytes(bytes) + " · " + files + " 个文件";
                if (bytes > 0 || files > 0) list.Add(item);
            }
            return list.OrderBy(i => i.Browser, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(i => i.Sensitive)
                .ThenBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void AddChromium(List<Candidate> list, string browser, string userData)
        {
            if (!Directory.Exists(userData)) return;
            string[] profiles;
            try
            {
                profiles = Directory.GetDirectories(userData)
                    .Where(d => d.EndsWith("Default", StringComparison.OrdinalIgnoreCase)
                        || Path.GetFileName(d).StartsWith("Profile ", StringComparison.OrdinalIgnoreCase)
                        || d.EndsWith("Guest Profile", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            }
            catch
            {
                return;
            }

            foreach (var profileDir in profiles)
            {
                var profile = Path.GetFileName(profileDir);
                Add(list, browser, profile, "缓存", "网页缓存、脚本缓存与 GPU 缓存",
                    Path.Combine(profileDir, "Cache"), false);
                Add(list, browser, profile, "缓存", "代码缓存",
                    Path.Combine(profileDir, "Code Cache"), false);
                Add(list, browser, profile, "缓存", "GPU 缓存",
                    Path.Combine(profileDir, "GPUCache"), false);
                Add(list, browser, profile, "缓存", "Service Worker 缓存",
                    Path.Combine(profileDir, @"Service Worker\CacheStorage"), false);
                Add(list, browser, profile, "缓存", "着色器缓存",
                    Path.Combine(profileDir, "ShaderCache"), false);
                Add(list, browser, profile, "Cookie", "登录状态与偏好（删除后需要重新登录网站）",
                    Path.Combine(profileDir, @"Network\Cookies"), true);
                Add(list, browser, profile, "浏览记录", "历史记录（删除后无法再查询）",
                    Path.Combine(profileDir, "History"), true);
                Add(list, browser, profile, "网站数据", "本地存储、IndexedDB 与站点设置",
                    Path.Combine(profileDir, @"Local Storage"), true);
                Add(list, browser, profile, "网站数据", "会话存储",
                    Path.Combine(profileDir, @"Session Storage"), true);
            }
        }

        private static void AddFirefox(List<Candidate> list, string profilesRoot)
        {
            if (!Directory.Exists(profilesRoot)) return;
            string[] profiles;
            try { profiles = Directory.GetDirectories(profilesRoot); }
            catch { return; }
            foreach (var profileDir in profiles)
            {
                var profile = Path.GetFileName(profileDir);
                Add(list, "Firefox", profile, "缓存", "网页缓存",
                    Path.Combine(profileDir, "cache2"), false);
                Add(list, "Firefox", profile, "缓存", "启动缓存",
                    Path.Combine(profileDir, "startupCache"), false);
                Add(list, "Firefox", profile, "缓存", "着色器缓存",
                    Path.Combine(profileDir, "shader-cache"), false);
                Add(list, "Firefox", profile, "Cookie", "Cookie 数据库（删除后需要重新登录）",
                    Path.Combine(profileDir, "cookies.sqlite"), true);
                Add(list, "Firefox", profile, "浏览记录", "历史记录数据库",
                    Path.Combine(profileDir, "places.sqlite"), true);
                Add(list, "Firefox", profile, "网站数据", "表单历史",
                    Path.Combine(profileDir, "formhistory.sqlite"), true);
            }
        }

        private static void Add(List<Candidate> list, string browser, string profile, string category,
            string description, string path, bool sensitive)
        {
            try
            {
                if (File.Exists(path) || Directory.Exists(path))
                {
                    list.Add(new Candidate
                    {
                        Browser = browser,
                        Profile = profile,
                        Category = category,
                        Description = description,
                        Path = path,
                        Sensitive = sensitive
                    });
                }
            }
            catch
            {
            }
        }

        private static void Measure(IEnumerable<string> paths, out long bytes, out int files)
        {
            bytes = 0;
            files = 0;
            var count = 0;
            foreach (var path in paths)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        bytes += new FileInfo(path).Length;
                        files++;
                        continue;
                    }
                    foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            bytes += new FileInfo(file).Length;
                            files++;
                        }
                        catch
                        {
                        }
                        if (++count > 200000) return;
                    }
                }
                catch
                {
                }
            }
        }

        public sealed class BrowserCleanupResult
        {
            public long BytesFreed { get; set; }
            public int FilesDeleted { get; set; }
            public int Failed { get; set; }
            public List<string> Errors { get; set; }
            public string Summary { get; set; }

            public BrowserCleanupResult()
            {
                Errors = new List<string>();
            }
        }

        public static BrowserCleanupResult Clean(IEnumerable<BrowserCleanupItem> items, DeleteMode mode,
            CancellationToken token)
        {
            var result = new BrowserCleanupResult();
            foreach (var item in items ?? Enumerable.Empty<BrowserCleanupItem>())
            {
                token.ThrowIfCancellationRequested();
                if (!item.Selected) continue;
                foreach (var path in item.Paths)
                {
                    if (!IsWithinKnownBrowserRoot(path))
                    {
                        result.Errors.Add("拒绝清理不认识的路径：" + path);
                        continue;
                    }
                    try
                    {
                        if (File.Exists(path))
                        {
                            var length = new FileInfo(path).Length;
                            if (DeletePath(path, mode, false))
                            {
                                result.BytesFreed += length;
                                result.FilesDeleted++;
                            }
                            else
                            {
                                result.Failed++;
                            }
                            continue;
                        }
                        if (!Directory.Exists(path)) continue;
                        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                var length = new FileInfo(file).Length;
                                if (DeletePath(file, mode, false))
                                {
                                    result.BytesFreed += length;
                                    result.FilesDeleted++;
                                }
                                else
                                {
                                    result.Failed++;
                                }
                            }
                            catch
                            {
                                result.Failed++;
                            }
                        }
                        try { Directory.Delete(path, true); } catch { }
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add(Path.GetFileName(path) + "：" + ex.Message);
                    }
                }
            }
            result.Summary = "释放约 " + SystemManagerFormat.Bytes(result.BytesFreed) + "，删除 "
                + result.FilesDeleted + " 个文件" + (result.Failed > 0 ? "，失败 " + result.Failed + " 个" : "") + "。";
            if (result.Errors.Count > 0) result.Summary += " 部分文件被浏览器占用。";
            return result;
        }

        private static bool DeletePath(string path, DeleteMode mode, bool allowDirectory)
        {
            try
            {
                if (mode == DeleteMode.RecycleBin)
                {
                    string error;
                    return CleanupNative.MoveToRecycleBin(new List<string> { path }, out error);
                }
                string deleteError;
                return CleanupNative.DeletePermanent(path, out deleteError);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsWithinKnownBrowserRoot(string path)
        {
            try
            {
                var full = Path.GetFullPath(path);
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (full.StartsWith(Path.GetFullPath(local), StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(Path.GetFullPath(roaming), StringComparison.OrdinalIgnoreCase))
                {
                    var lower = full.ToLowerInvariant();
                    return lower.Contains(@"\user data\") || lower.Contains(@"\opera stable\")
                        || lower.Contains(@"\firefox\profiles\") || lower.Contains(@"\360chrome\")
                        || lower.Contains(@"\qqbrowser\") || lower.Contains(@"\brave-browser\")
                        || lower.Contains(@"\vivaldi\");
                }
            }
            catch
            {
            }
            return false;
        }
    }

    /// <summary>桌面/开始菜单/任务栏的失效快捷方式。</summary>
    public static class ShortcutCleaner
    {
        public static List<BrokenShortcut> Scan()
        {
            var items = new List<BrokenShortcut>();
            foreach (var root in Roots())
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    {
                        try
                        {
                            var target = string.Empty;
                            var arguments = string.Empty;
                            CommandLineUtil.ResolveShortcut(file, out target, out arguments);
                            if (string.IsNullOrWhiteSpace(target)) continue;
                            if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;

                            var reason = string.Empty;
                            if (!File.Exists(target) && !Directory.Exists(target))
                            {
                                var rootDrive = Path.GetPathRoot(target);
                                if (!string.IsNullOrEmpty(rootDrive))
                                {
                                    try
                                    {
                                        var drive = new DriveInfo(rootDrive);
                                        if (!drive.IsReady) reason = "目标驱动器当前不可用";
                                    }
                                    catch
                                    {
                                    }
                                }
                                if (string.IsNullOrEmpty(reason)) reason = "目标不存在";
                            }
                            if (string.IsNullOrEmpty(reason)) continue;

                            long size = 0;
                            try { size = new FileInfo(file).Length; } catch { }
                            items.Add(new BrokenShortcut
                            {
                                Path = file,
                                Target = target,
                                Reason = reason,
                                Size = size
                            });
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
            }
            return items.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static IEnumerable<string> Roots()
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        }

        public static bool Delete(BrokenShortcut item, bool permanent, out string error)
        {
            error = string.Empty;
            if (item == null || string.IsNullOrWhiteSpace(item.Path))
            {
                error = "没有选择快捷方式。";
                return false;
            }
            if (!string.Equals(Path.GetExtension(item.Path), ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                error = "只允许删除 .lnk 快捷方式。";
                return false;
            }
            if (!IsUnderRoots(item.Path))
            {
                error = "这个快捷方式不在桌面/开始菜单/任务栏范围内，已拒绝。";
                return false;
            }
            try
            {
                if (!permanent)
                {
                    return CleanupNative.MoveToRecycleBin(new List<string> { item.Path }, out error);
                }
                return CleanupNative.DeletePermanent(item.Path, out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool IsUnderRoots(string path)
        {
            var full = Path.GetFullPath(path);
            foreach (var root in Roots())
            {
                try
                {
                    if (!string.IsNullOrEmpty(root) && full.StartsWith(Path.GetFullPath(root),
                        StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch
                {
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 文件粉碎：多次随机覆写后删除。SSD 的磨损均衡无法保证物理覆写，界面会明确说明。
    /// 不跟随符号链接/目录联接，拒绝系统关键目录。
    /// </summary>
    public static class FileShredder
    {
        public sealed class ShredResult
        {
            public int FilesShredded { get; set; }
            public long BytesShredded { get; set; }
            public int Failed { get; set; }
            public List<string> Errors { get; set; }
            public string Summary { get; set; }

            public ShredResult()
            {
                Errors = new List<string>();
            }
        }

        public static ShredResult Shred(IEnumerable<string> paths, int passes, CancellationToken token,
            Action<string> progress)
        {
            var result = new ShredResult();
            passes = Math.Max(1, Math.Min(3, passes));
            var random = new Random(BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0));
            foreach (var path in paths ?? Enumerable.Empty<string>())
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(path)) continue;
                string full;
                try { full = Path.GetFullPath(path); }
                catch (Exception ex)
                {
                    result.Errors.Add(path + "：" + ex.Message);
                    result.Failed++;
                    continue;
                }
                if (IsRefused(full, out var reason))
                {
                    result.Errors.Add(full + "：" + reason);
                    result.Failed++;
                    continue;
                }
                if (Directory.Exists(full))
                {
                    ShredDirectory(full, passes, token, progress, random, result);
                    continue;
                }
                if (File.Exists(full))
                {
                    ShredFile(full, passes, token, progress, random, result);
                }
            }
            result.Summary = "粉碎 " + result.FilesShredded + " 个文件，共 "
                + SystemManagerFormat.Bytes(result.BytesShredded)
                + (result.Failed > 0 ? "，失败 " + result.Failed + " 个" : "") + "。";
            return result;
        }

        private static void ShredDirectory(string root, int passes, CancellationToken token,
            Action<string> progress, Random random, ShredResult result)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            var directories = new List<string>();
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var current = stack.Pop();
                directories.Add(current);
                try
                {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(current))
                    {
                        token.ThrowIfCancellationRequested();
                        var info = new FileInfo(entry);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            // 不跟随链接：只删除链接本身
                            try { File.Delete(entry); } catch { }
                            continue;
                        }
                        if ((info.Attributes & FileAttributes.Directory) != 0)
                        {
                            stack.Push(entry);
                        }
                        else
                        {
                            ShredFile(entry, passes, token, progress, random, result);
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.Errors.Add(current + "：" + ex.Message);
                }
            }
            for (var i = directories.Count - 1; i >= 0; i--)
            {
                try { Directory.Delete(directories[i], false); }
                catch { }
            }
        }

        private static void ShredFile(string path, int passes, CancellationToken token,
            Action<string> progress, Random random, ShredResult result)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    File.Delete(path);
                    return;
                }
                if (info.IsReadOnly) info.IsReadOnly = false;
                var length = info.Length;
                if (progress != null) progress("正在粉碎：" + path);
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None,
                    1024 * 1024))
                {
                    var buffer = new byte[1024 * 1024];
                    for (var pass = 0; pass < passes; pass++)
                    {
                        stream.Position = 0;
                        long written = 0;
                        while (written < length)
                        {
                            token.ThrowIfCancellationRequested();
                            random.NextBytes(buffer);
                            var chunk = (int)Math.Min(buffer.Length, length - written);
                            stream.Write(buffer, 0, chunk);
                            written += chunk;
                        }
                        stream.Flush(true);
                    }
                }
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                result.FilesShredded++;
                result.BytesShredded += length;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Failed++;
                if (result.Errors.Count < 40) result.Errors.Add(path + "：" + ex.Message);
            }
        }

        private static bool IsRefused(string fullPath, out string reason)
        {
            reason = string.Empty;
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            if (IsSameOrInside(fullPath, system, true)
                || IsSameOrInside(fullPath, windows, false)
                || IsSameOrInside(fullPath, programFiles, false)
                || IsSameOrInside(fullPath, programFilesX86, false)
                || IsSameOrInside(fullPath, programData, false)
                || IsSameOrInside(fullPath, profile, true))
            {
                reason = "这是系统目录、程序目录或用户配置根目录，不允许粉碎。";
                return true;
            }
            var root = Path.GetPathRoot(fullPath);
            if (string.Equals(fullPath.TrimEnd('\\'), (root ?? "").TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase))
            {
                reason = "不允许粉碎整个驱动器。";
                return true;
            }
            return false;
        }

        private static bool IsSameOrInside(string path, string parent, bool allowInside)
        {
            if (string.IsNullOrEmpty(parent)) return false;
            var p = Path.GetFullPath(parent).TrimEnd('\\');
            var f = Path.GetFullPath(path).TrimEnd('\\');
            if (string.Equals(f, p, StringComparison.OrdinalIgnoreCase)) return true;
            if (!allowInside) return false;
            return f.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)
                && f.IndexOf('\\', p.Length + 1) < 0; // 只拦用户配置根目录本身
        }
    }
}
