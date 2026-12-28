using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// 清理路径守卫（移植 BitBroom PathGuard）：
    /// 1. 规则根必须完全限定、不含 ..、不是盘符根、位于受信基线之下且更深一层；
    /// 2. 拒绝用户目录、桌面/文档/下载、Windows 关键子目录、Program Files（受信程序除外）；
    /// 3. 系统盘根下只允许白名单目录（NVIDIA/AMD/Intel/Windows.old/$Windows.~BT 等）；
    /// 4. 禁止重解析点（junction/symlink），避免误删链接目标；
    /// 5. 删除前二次校验候选文件必须位于规则根内，且不是云占位文件。
    /// </summary>
    public static class CleanupPathGuard
    {
        private const int FileAttributeOffline = 0x00001000;
        private const int FileAttributeRecallOnOpen = 0x00040000;
        private const int FileAttributeRecallOnDataAccess = 0x00400000;

        private static readonly object SyncRoot = new object();
        private static HashSet<string> _forbiddenExact;
        private static List<string> _forbiddenSubtrees;
        private static List<string> _programFiles;
        private static HashSet<string> _systemRootAllowList;
        private static string _systemDrive;

        private static void EnsureInitialized()
        {
            if (_forbiddenExact != null)
            {
                return;
            }
            lock (SyncRoot)
            {
                if (_forbiddenExact != null)
                {
                    return;
                }

                var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                _systemDrive = Path.GetPathRoot(windows) ?? "C:\\";

                _forbiddenExact = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    Normalize(userProfile),
                    Normalize(localAppData),
                    Normalize(appData),
                    Normalize(commonAppData),
                    Normalize(windows),
                    Normalize(_systemDrive),
                    Normalize(Path.Combine(_systemDrive, "Users")),
                    Normalize(Path.Combine(localAppData, "Packages"))
                };

                _forbiddenSubtrees = new List<string>();
                AddSubtree(userProfile, "Desktop");
                AddSubtree(userProfile, "Documents");
                AddSubtree(userProfile, "Pictures");
                AddSubtree(userProfile, "Music");
                AddSubtree(userProfile, "Videos");
                AddSubtree(userProfile, "Downloads");
                AddEnvSubtree("OneDrive");
                AddEnvSubtree("OneDriveConsumer");
                AddEnvSubtree("OneDriveCommercial");
                AddSubtree(windows, "System32");
                AddSubtree(windows, "SysWOW64");
                AddSubtree(windows, "WinSxS");
                AddSubtree(windows, "Fonts");
                AddSubtree(windows, "Boot");
                AddSubtree(windows, "servicing");
                AddSubtree(windows, "SystemApps");
                AddSubtree(windows, "SystemResources");

                _programFiles = new List<string>
                {
                    Normalize(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
                    Normalize(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86))
                }.Where(x => !string.IsNullOrEmpty(x) && x != "\\").Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                _systemRootAllowList = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "NVIDIA", "AMD", "Intel", "Windows.old", "$Windows.~BT", "$Windows.~WS",
                    "$GetCurrent", "$SysReset", "ESD"
                };
            }
        }

        private static void AddSubtree(string root, string name)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }
            var path = Normalize(Path.Combine(root, name));
            if (!string.IsNullOrEmpty(path))
            {
                _forbiddenSubtrees.Add(path);
            }
        }

        private static void AddEnvSubtree(string variable)
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value))
            {
                var path = Normalize(value);
                if (!string.IsNullOrEmpty(path))
                {
                    _forbiddenSubtrees.Add(path);
                }
            }
        }

        /// <summary>
        /// 规范化：展开环境变量、去引号、转全路径、去掉末尾分隔符（盘符根保留）。
        /// </summary>
        public static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }
            var value = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (value.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                value = value.Substring(4);
            }
            try
            {
                value = Path.GetFullPath(value);
            }
            catch
            {
                return string.Empty;
            }
            if (value.Length == 3 && value[1] == ':' && (value[2] == '\\' || value[2] == '/'))
            {
                return char.ToUpperInvariant(value[0]) + ":\\";
            }
            return value.TrimEnd('\\', '/');
        }

        public static bool ContainsDotDot(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return false;
            }
            var parts = rawPath.Replace('/', '\\').Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Any(x => x == "..");
        }

        public static bool IsDriveRoot(string normalizedPath)
        {
            return normalizedPath.Length == 3 && normalizedPath[1] == ':';
        }

        public static bool IsUnderOrEqual(string candidate, string root)
        {
            var left = Normalize(candidate);
            var right = Normalize(root);
            if (left.Length == 0 || right.Length == 0)
            {
                return false;
            }
            if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            var prefix = right.EndsWith("\\", StringComparison.Ordinal) ? right : right + "\\";
            return left.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsUnder(string candidate, string root)
        {
            return !string.Equals(Normalize(candidate), Normalize(root), StringComparison.OrdinalIgnoreCase)
                   && IsUnderOrEqual(candidate, root);
        }

        public static bool IsForbidden(string path, out string reason)
        {
            EnsureInitialized();
            reason = string.Empty;
            var normalized = Normalize(path);
            if (normalized.Length == 0)
            {
                reason = "路径无效";
                return true;
            }
            // 事件日志是 BitBroom Advanced 规则，位于 System32 下，单独放行（仍需管理员且默认关闭）。
            var winevt = Normalize(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32", "winevt", "Logs"));
            if (!string.IsNullOrEmpty(winevt) && IsUnderOrEqual(normalized, winevt))
            {
                return false;
            }

            if (_forbiddenExact.Contains(normalized))
            {
                reason = "系统/用户目录根不允许作为清理目标";
                return true;
            }
            foreach (var subtree in _forbiddenSubtrees)
            {
                if (IsUnderOrEqual(normalized, subtree))
                {
                    reason = "位于受保护目录：" + subtree;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 校验规则根。baseRoot 为受信基线（目录或盘符根），规则根必须比基线更深一层。
        /// allowProgramFiles 仅对 Steam 等受信程序目录开放。
        /// </summary>
        public static bool ValidateRuleRoot(string path, string baseRoot, bool allowProgramFiles, out string reason)
        {
            EnsureInitialized();
            reason = string.Empty;
            if (ContainsDotDot(path))
            {
                reason = "路径包含 ..";
                return false;
            }
            var normalized = Normalize(path);
            if (normalized.Length == 0 || !Path.IsPathRooted(normalized))
            {
                reason = "路径必须是完全限定路径";
                return false;
            }
            if (IsDriveRoot(normalized))
            {
                reason = "不允许直接清理盘符根";
                return false;
            }

            var baseNormalized = Normalize(baseRoot);
            if (baseNormalized.Length == 0)
            {
                reason = "受信基线无效";
                return false;
            }
            if (!IsUnderOrEqual(normalized, baseNormalized))
            {
                reason = "路径不在受信基线内";
                return false;
            }
            if (GetDepth(normalized) <= GetDepth(baseNormalized))
            {
                reason = "路径层级不足，必须位于基线之下";
                return false;
            }

            string forbidden;
            if (IsForbidden(normalized, out forbidden))
            {
                reason = forbidden;
                return false;
            }

            if (!allowProgramFiles && _programFiles.Any(x => IsUnderOrEqual(normalized, x)))
            {
                reason = "Program Files 默认受保护，仅允许受信程序目录";
                return false;
            }

            if (IsUnderOrEqual(normalized, _systemDrive))
            {
                var relative = normalized.Substring(_systemDrive.Length).Trim('\\');
                var first = relative.Split('\\').FirstOrDefault();
                if (GetDepth(normalized) == 1 && !string.IsNullOrEmpty(first) && !_systemRootAllowList.Contains(first))
                {
                    reason = "系统盘根目录下的自定义目录不在白名单内";
                    return false;
                }
            }

            if (HasReparsePointBetween(baseNormalized, normalized))
            {
                reason = "路径包含重解析点（junction/symlink）";
                return false;
            }
            return true;
        }

        /// <summary>
        /// 删除前二次校验：候选文件必须位于规则根内，且不落入受保护目录。
        /// </summary>
        public static bool ValidateDeletePath(string candidate, string ruleRoot, out string reason)
        {
            EnsureInitialized();
            reason = string.Empty;
            var normalized = Normalize(candidate);
            var root = Normalize(ruleRoot);
            if (normalized.Length == 0 || root.Length == 0)
            {
                reason = "路径无效";
                return false;
            }
            if (!IsUnderOrEqual(normalized, root))
            {
                reason = "文件不在规则根内";
                return false;
            }
            string forbidden;
            if (IsForbidden(normalized, out forbidden))
            {
                reason = forbidden;
                return false;
            }
            if (HasReparsePointBetween(root, normalized))
            {
                reason = "路径包含重解析点";
                return false;
            }
            return true;
        }

        /// <summary>
        /// 云占位/离线文件判断：OneDrive 等占位文件删除会触发下载或丢失云端内容，直接跳过。
        /// </summary>
        public static bool IsCloudOrOffline(FileAttributes attributes)
        {
            var raw = (int)attributes;
            return (raw & FileAttributeOffline) != 0
                   || (raw & FileAttributeRecallOnOpen) != 0
                   || (raw & FileAttributeRecallOnDataAccess) != 0;
        }

        public static bool IsSafeFile(string path, bool skipCloud, out string reason)
        {
            reason = string.Empty;
            try
            {
                var attributes = GetAttributes(path);
                if (attributes == (FileAttributes)(-1))
                {
                    reason = "无法读取文件属性";
                    return false;
                }
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    reason = "不是文件";
                    return false;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    reason = "重解析点";
                    return false;
                }
                if (skipCloud && IsCloudOrOffline(attributes))
                {
                    reason = "云端占位/离线文件";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }
        }

        public static FileAttributes GetAttributes(string path)
        {
            try
            {
                return File.GetAttributes(ToExtendedPath(path));
            }
            catch
            {
                return (FileAttributes)(-1);
            }
        }

        public static string ToExtendedPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 248)
            {
                return path;
            }
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                return path;
            }
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return @"\\?\UNC\" + path.Substring(2);
            }
            return @"\\?\" + path;
        }

        private static bool HasReparsePointBetween(string baseRoot, string path)
        {
            try
            {
                var baseNormalized = Normalize(baseRoot);
                var target = Normalize(path);
                if (!IsUnderOrEqual(target, baseNormalized))
                {
                    return true;
                }
                var relative = target.Length == baseNormalized.Length
                    ? string.Empty
                    : target.Substring(baseNormalized.Length).Trim('\\');
                var current = baseNormalized;
                foreach (var segment in relative.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    current = current.EndsWith("\\", StringComparison.Ordinal)
                        ? current + segment
                        : current + "\\" + segment;
                    if (!Directory.Exists(ToExtendedPath(current)) && !File.Exists(ToExtendedPath(current)))
                    {
                        break;
                    }
                    var attributes = GetAttributes(current);
                    if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static int GetDepth(string normalizedPath)
        {
            if (string.IsNullOrEmpty(normalizedPath))
            {
                return -1;
            }
            var trimmed = normalizedPath.TrimEnd('\\');
            if (trimmed.Length <= 2 && (trimmed.Length == 2 && trimmed[1] == ':' || trimmed.Length == 1))
            {
                return 0;
            }
            return trimmed.Split('\\').Length - 1;
        }
    }
}
