using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// 风险等级：Safe 可放心清理；Caution 会拖慢下一次启动/更新；Advanced 需要管理员且不可回退。
    /// </summary>
    public enum CleanupRisk
    {
        Safe = 0,
        Caution = 1,
        Advanced = 2
    }

    public enum CleanupAction
    {
        Delete = 0,
        EmptyRecycleBin = 1
    }

    public enum DeleteMode
    {
        Simulate = 0,
        RecycleBin = 1,
        Permanent = 2
    }

    /// <summary>
    /// 一条清理规则。扫描与清理共用同一份枚举逻辑（两阶段校验，参考 BitBroom）。
    /// </summary>
    public sealed class CleanupRule
    {
        public string Id { get; set; }
        public string CategoryId { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public CleanupRisk Risk { get; set; }
        public CleanupAction Action { get; set; }
        public bool NeedsAdmin { get; set; }
        public bool DefaultEnabled { get; set; }
        /// <summary>null 继承全局最小文件年龄；0 表示不限制年龄；&gt;0 覆盖全局值。</summary>
        public int? MaxAgeHours { get; set; }
        public bool Recursive { get; set; }
        public bool DeleteEmptyFolders { get; set; }
        public bool AllowPermanentDelete { get; set; }
        public bool IsCustom { get; set; }
        /// <summary>目录模板，可含环境变量与 * 通配目录段。</summary>
        public List<string> Paths { get; } = new List<string>();
        /// <summary>固定文件（如 memory.dmp）。</summary>
        public List<string> FixedFiles { get; } = new List<string>();
        /// <summary>包含的文件名/相对路径通配；为空表示全部。</summary>
        public List<string> Includes { get; } = new List<string>();
        public List<string> Excludes { get; } = new List<string>();

        public string RiskText
        {
            get
            {
                switch (Risk)
                {
                    case CleanupRisk.Caution: return "谨慎";
                    case CleanupRisk.Advanced: return "高级";
                    default: return "安全";
                }
            }
        }

        public CleanupRule Clone()
        {
            var clone = new CleanupRule
            {
                Id = Id,
                CategoryId = CategoryId,
                Name = Name,
                Description = Description,
                Risk = Risk,
                Action = Action,
                NeedsAdmin = NeedsAdmin,
                DefaultEnabled = DefaultEnabled,
                MaxAgeHours = MaxAgeHours,
                Recursive = Recursive,
                DeleteEmptyFolders = DeleteEmptyFolders,
                AllowPermanentDelete = AllowPermanentDelete,
                IsCustom = IsCustom
            };
            clone.Paths.AddRange(Paths);
            clone.FixedFiles.AddRange(FixedFiles);
            clone.Includes.AddRange(Includes);
            clone.Excludes.AddRange(Excludes);
            return clone;
        }
    }

    public sealed class CleanupCategory
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public List<CleanupRule> Rules { get; set; }

        public CleanupCategory()
        {
            Rules = new List<CleanupRule>();
        }
    }

    public sealed class CleanupOptions
    {
        /// <summary>全局最小文件年龄（小时）。规避刚下载/正在使用的文件。</summary>
        public int MinAgeHours { get; set; } = 24;
        public bool SkipCloudPlaceholders { get; set; } = true;
        public bool ScanSystemDriveHogs { get; set; } = true;
        public CancellationToken Token { get; set; }
    }

    public sealed class CleanupRuleResult
    {
        public CleanupRule Rule { get; set; }
        public long Bytes { get; set; }
        public int Files { get; set; }
        public bool Skipped { get; set; }
        public string SkipReason { get; set; }
        public List<string> Roots { get; set; }

        public CleanupRuleResult()
        {
            Roots = new List<string>();
        }
    }

    public sealed class CleanupScanSummary
    {
        public DateTime CompletedAtUtc { get; set; }
        public long TotalBytes { get; set; }
        public int TotalFiles { get; set; }
        public List<CleanupRuleResult> Results { get; set; }

        public CleanupScanSummary()
        {
            Results = new List<CleanupRuleResult>();
        }
    }

    public sealed class CleanupProgress
    {
        public string RuleId { get; set; }
        public string Message { get; set; }
        public int Completed { get; set; }
        public int Total { get; set; }
        public long Bytes { get; set; }
        public double Percent
        {
            get { return Total <= 0 ? 0 : Math.Min(100, Completed * 100.0 / Total); }
        }
    }

    public sealed class CleanupResult
    {
        public long DeletedBytes { get; set; }
        public int DeletedFiles { get; set; }
        public int RecycledFiles { get; set; }
        public int FailedFiles { get; set; }
        public int RemovedFolders { get; set; }
        public DeleteMode Mode { get; set; }
        public string LogPath { get; set; }
        public List<string> Errors { get; set; } = new List<string>();
    }

    public sealed class DuplicateFile
    {
        public string Path { get; set; }
        public long Size { get; set; }
        public DateTime LastWriteUtc { get; set; }
    }

    public sealed class DuplicateGroup
    {
        public long Size { get; set; }
        public List<DuplicateFile> Files { get; set; } = new List<DuplicateFile>();
        public long WastedBytes
        {
            get { return Size * Math.Max(0, Files.Count - 1); }
        }
    }

    public sealed class DuplicateScanResult
    {
        public List<DuplicateGroup> Groups { get; set; } = new List<DuplicateGroup>();
        public long WastedBytes { get; set; }
        public int ScannedFiles { get; set; }
        public List<string> Roots { get; set; } = new List<string>();
        public string Error { get; set; }
    }

    public sealed class LargeFileItem
    {
        public string Path { get; set; }
        public long Size { get; set; }
        public DateTime LastWriteUtc { get; set; }
    }

    public sealed class FileTypeSummary
    {
        public string Extension { get; set; }
        public long TotalBytes { get; set; }
        public int Count { get; set; }
    }

    public sealed class DiskAnalysisResult
    {
        public List<LargeFileItem> TopFiles { get; set; } = new List<LargeFileItem>();
        public List<FileTypeSummary> Types { get; set; } = new List<FileTypeSummary>();
        public long TotalBytes { get; set; }
        public int TotalFiles { get; set; }
        public int ErrorCount { get; set; }
        public string Error { get; set; }
    }

    public enum SpaceHogSeverity
    {
        Info = 0,
        Warning = 1,
        Heavy = 2
    }

    public sealed class SpaceHogItem
    {
        public string Title { get; set; }
        public string Detail { get; set; }
        public string Path { get; set; }
        public long Bytes { get; set; }
        public SpaceHogSeverity Severity { get; set; }
        public bool CanClean { get; set; }
        public string Advice { get; set; }
    }

    public sealed class SpaceHogReport
    {
        public List<SpaceHogItem> Items { get; set; } = new List<SpaceHogItem>();
        public DateTime CompletedAtUtc { get; set; }
    }

    /// <summary>
    /// 人类可读的字节数解析（二进制 1024 基数，参考 BitBroom ByteSizeParser）。
    /// 纯数字仅在 ≥1MiB 时接受，避免把 "512" 误判成 512 字节。
    /// </summary>
    public static class ByteSize
    {
        public static bool TryParse(string text, out long bytes)
        {
            bytes = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            var value = text.Trim().Replace(" ", string.Empty).ToUpperInvariant();
            var multiplier = 1L;
            string number;
            if (value.EndsWith("TB"))
            {
                multiplier = 1024L * 1024 * 1024 * 1024;
                number = value.Substring(0, value.Length - 2);
            }
            else if (value.EndsWith("GB"))
            {
                multiplier = 1024L * 1024 * 1024;
                number = value.Substring(0, value.Length - 2);
            }
            else if (value.EndsWith("MB"))
            {
                multiplier = 1024L * 1024;
                number = value.Substring(0, value.Length - 2);
            }
            else if (value.EndsWith("KB"))
            {
                multiplier = 1024L;
                number = value.Substring(0, value.Length - 2);
            }
            else if (value.EndsWith("B"))
            {
                number = value.Substring(0, value.Length - 1);
            }
            else
            {
                number = value;
            }

            double parsed;
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) || parsed < 0)
            {
                return false;
            }
            var result = parsed * multiplier;
            if (multiplier == 1 && result < 1024 * 1024)
            {
                return false;
            }
            if (result > long.MaxValue)
            {
                return false;
            }
            bytes = (long)Math.Round(result);
            return true;
        }

        public static string Format(long bytes)
        {
            if (bytes < 1024)
            {
                return bytes + " B";
            }
            string[] units = { "KB", "MB", "GB", "TB" };
            double value = bytes;
            var unit = -1;
            do
            {
                value /= 1024;
                unit++;
            } while (value >= 1024 && unit < units.Length - 1);
            return value.ToString(value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00", CultureInfo.InvariantCulture) + " " + units[unit];
        }
    }

    /// <summary>
    /// 通配匹配：* 任意字符、? 单字符，其余字符转义。缓存已编译正则。
    /// </summary>
    public static class GlobMatcher
    {
        private static readonly Dictionary<string, Regex> Cache =
            new Dictionary<string, Regex>(StringComparer.OrdinalIgnoreCase);

        private static readonly object SyncRoot = new object();

        public static bool IsMatch(string name, IEnumerable<string> patterns)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            var list = patterns == null ? null : patterns.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            if (list == null || list.Count == 0)
            {
                return true;
            }
            foreach (var pattern in list)
            {
                if (GetRegex(pattern.Trim()).IsMatch(name))
                {
                    return true;
                }
            }
            return false;
        }

        private static Regex GetRegex(string pattern)
        {
            lock (SyncRoot)
            {
                Regex regex;
                if (Cache.TryGetValue(pattern, out regex))
                {
                    return regex;
                }
                var builder = new StringBuilder("^");
                foreach (var ch in pattern)
                {
                    switch (ch)
                    {
                        case '*':
                            builder.Append(".*");
                            break;
                        case '?':
                            builder.Append('.');
                            break;
                        default:
                            builder.Append(Regex.Escape(ch.ToString()));
                            break;
                    }
                }
                builder.Append("$");
                regex = new Regex(builder.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                Cache[pattern] = regex;
                return regex;
            }
        }
    }

    /// <summary>
    /// 扫描/清理共用的文件候选。
    /// </summary>
    internal sealed class CleanupFileCandidate
    {
        public string Path;
        public string Root;
        public long Length;
        public DateTime LastWriteUtc;
    }
}
