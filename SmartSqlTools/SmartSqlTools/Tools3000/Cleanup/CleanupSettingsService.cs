using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// 清理设置（JSON，独立于 Tools3000Config，参考 PowerToys 模块化设置）。
    /// 记录全局年龄下限、被关闭的规则、自定义目录与上次扫描时间。
    /// </summary>
    public sealed class CleanupSettings
    {
        public int MinAgeHours { get; set; } = 24;
        public bool PreferRecycleBin { get; set; } = true;
        public bool DeepSpaceScan { get; set; }
        public DateTime LastScanUtc { get; set; }
        public List<string> DisabledRules { get; set; } = new List<string>();
        public List<string> CustomFolders { get; set; } = new List<string>();

        public bool IsEnabled(CleanupRule rule)
        {
            if (rule == null)
            {
                return false;
            }
            if (DisabledRules == null)
            {
                DisabledRules = new List<string>();
            }
            return !DisabledRules.Any(x => string.Equals(x, rule.Id, StringComparison.OrdinalIgnoreCase));
        }

        public void SetEnabled(CleanupRule rule, bool enabled)
        {
            if (rule == null)
            {
                return;
            }
            if (DisabledRules == null)
            {
                DisabledRules = new List<string>();
            }
            DisabledRules.RemoveAll(x => string.Equals(x, rule.Id, StringComparison.OrdinalIgnoreCase));
            if (!enabled)
            {
                DisabledRules.Add(rule.Id);
            }
        }
    }

    public static class CleanupSettingsService
    {
        private const int MaxCustomFolders = 32;
        private static readonly object SyncRoot = new object();

        public static string SettingsPath
        {
            get
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SmartSQL");
                return Path.Combine(dir, "CleanupSettings.json");
            }
        }

        public static CleanupSettings Load()
        {
            lock (SyncRoot)
            {
                try
                {
                    if (File.Exists(SettingsPath))
                    {
                        var settings = JsonConvert.DeserializeObject<CleanupSettings>(
                            File.ReadAllText(SettingsPath, Encoding.UTF8));
                        if (settings != null)
                        {
                            Normalize(settings);
                            return settings;
                        }
                    }
                }
                catch
                {
                }
                return new CleanupSettings();
            }
        }

        public static void Save(CleanupSettings settings)
        {
            if (settings == null)
            {
                return;
            }
            lock (SyncRoot)
            {
                Normalize(settings);
                try
                {
                    var path = SettingsPath;
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    var temp = path + ".tmp";
                    File.WriteAllText(temp, JsonConvert.SerializeObject(settings, Formatting.Indented),
                        new UTF8Encoding(false));
                    if (File.Exists(path))
                    {
                        try
                        {
                            File.Replace(temp, path, null);
                        }
                        catch
                        {
                            File.Copy(temp, path, true);
                            File.Delete(temp);
                        }
                    }
                    else
                    {
                        File.Move(temp, path);
                    }
                }
                catch
                {
                }
            }
        }

        private static void Normalize(CleanupSettings settings)
        {
            if (settings.DisabledRules == null)
            {
                settings.DisabledRules = new List<string>();
            }
            if (settings.CustomFolders == null)
            {
                settings.CustomFolders = new List<string>();
            }
            if (settings.MinAgeHours < 0)
            {
                settings.MinAgeHours = 0;
            }
            if (settings.MinAgeHours > 720)
            {
                settings.MinAgeHours = 720;
            }

            var normalized = new List<string>();
            foreach (var folder in settings.CustomFolders)
            {
                var path = CleanupPathGuard.Normalize(folder);
                if (string.IsNullOrEmpty(path) || !Directory.Exists(CleanupPathGuard.ToExtendedPath(path)))
                {
                    continue;
                }
                if (normalized.Any(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                normalized.Add(path);
                if (normalized.Count >= MaxCustomFolders)
                {
                    break;
                }
            }
            settings.CustomFolders = normalized;
        }

        /// <summary>
        /// 生成带启用状态与自定义目录的分类树。返回的规则对象可直接用于扫描。
        /// </summary>
        public static List<CleanupCategory> BuildCategories(CleanupSettings settings)
        {
            if (settings == null)
            {
                settings = new CleanupSettings();
            }
            Normalize(settings);
            var categories = new List<CleanupCategory>();
            foreach (var source in CleanupCatalog.GetCategories())
            {
                var category = new CleanupCategory
                {
                    Id = source.Id,
                    Name = source.Name,
                    Description = source.Description
                };
                foreach (var rule in source.Rules)
                {
                    if (rule.IsCustom)
                    {
                        continue;
                    }
                    var clone = rule.Clone();
                    clone.DefaultEnabled = settings.IsEnabled(rule);
                    category.Rules.Add(clone);
                }
                if (string.Equals(category.Id, "advanced", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var folder in settings.CustomFolders)
                    {
                        category.Rules.Add(BuildCustomRule(settings, folder));
                    }
                }
                categories.Add(category);
            }
            return categories;
        }

        private static CleanupRule BuildCustomRule(CleanupSettings settings, string folder)
        {
            var name = Path.GetFileName(folder.TrimEnd('\\'));
            if (string.IsNullOrEmpty(name))
            {
                name = folder;
            }
            var rule = new CleanupRule
            {
                Id = GetCustomRuleId(folder),
                CategoryId = "advanced",
                Name = "自定义：" + name,
                Description = folder,
                Risk = CleanupRisk.Caution,
                DefaultEnabled = true,
                Recursive = true,
                MaxAgeHours = null,
                DeleteEmptyFolders = true,
                AllowPermanentDelete = true,
                IsCustom = true
            };
            rule.Paths.Add(folder);
            return rule;
        }

        public static string GetCustomRuleId(string folder)
        {
            return "custom|" + CleanupPathGuard.Normalize(folder);
        }

        public static bool TryAddCustomFolder(CleanupSettings settings, string folder, out string error)
        {
            error = string.Empty;
            if (settings == null)
            {
                error = "设置未加载";
                return false;
            }
            Normalize(settings);
            if (settings.CustomFolders.Count >= MaxCustomFolders)
            {
                error = "自定义目录最多 " + MaxCustomFolders + " 个";
                return false;
            }
            if (CleanupPathGuard.ContainsDotDot(folder))
            {
                error = "路径不能包含 ..";
                return false;
            }
            var path = CleanupPathGuard.Normalize(folder);
            if (string.IsNullOrEmpty(path) || !Directory.Exists(CleanupPathGuard.ToExtendedPath(path)))
            {
                error = "目录不存在";
                return false;
            }
            if (CleanupPathGuard.IsDriveRoot(path))
            {
                error = "不能添加盘符根目录";
                return false;
            }
            var parent = Path.GetDirectoryName(path);
            string reason;
            if (!CleanupPathGuard.ValidateRuleRoot(path, parent, false, out reason))
            {
                error = reason;
                return false;
            }
            if (settings.CustomFolders.Any(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)))
            {
                error = "该目录已添加";
                return false;
            }
            settings.CustomFolders.Add(path);
            return true;
        }

        public static void RemoveCustomFolder(CleanupSettings settings, string folder)
        {
            if (settings == null || settings.CustomFolders == null)
            {
                return;
            }
            settings.CustomFolders.RemoveAll(x =>
                string.Equals(CleanupPathGuard.Normalize(x), CleanupPathGuard.Normalize(folder),
                    StringComparison.OrdinalIgnoreCase));
        }
    }
}
