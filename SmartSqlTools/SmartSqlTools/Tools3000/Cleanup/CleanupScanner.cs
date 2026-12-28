using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// 清理扫描器（移植 BitBroom CleaningEngine 的扫描阶段）：
    /// 解析通配目录、按年龄与属性过滤、只统计不删除。清理阶段会重新枚举并二次校验。
    /// </summary>
    public static class CleanupScanner
    {
        public static CleanupScanSummary Scan(IEnumerable<CleanupRule> rules, CleanupOptions options,
            IProgress<CleanupProgress> progress)
        {
            var list = (rules ?? Enumerable.Empty<CleanupRule>()).Where(x => x != null).ToList();
            var summary = new CleanupScanSummary { CompletedAtUtc = DateTime.UtcNow };
            var index = 0;
            foreach (var rule in list)
            {
                options.Token.ThrowIfCancellationRequested();
                if (progress != null)
                {
                    progress.Report(new CleanupProgress
                    {
                        RuleId = rule.Id,
                        Message = "正在扫描：" + rule.Name,
                        Completed = index,
                        Total = list.Count
                    });
                }

                var result = ScanRule(rule, options, progress);
                summary.Results.Add(result);
                summary.TotalBytes += result.Bytes;
                summary.TotalFiles += result.Files;
                index++;
            }

            if (progress != null)
            {
                progress.Report(new CleanupProgress
                {
                    Message = "扫描完成",
                    Completed = list.Count,
                    Total = list.Count,
                    Bytes = summary.TotalBytes
                });
            }
            return summary;
        }

        public static CleanupRuleResult ScanRule(CleanupRule rule, CleanupOptions options,
            IProgress<CleanupProgress> progress)
        {
            var result = new CleanupRuleResult { Rule = rule };
            if (rule.Action == CleanupAction.EmptyRecycleBin)
            {
                long bytes;
                int items;
                if (CleanupNative.TryGetRecycleBinSize(out bytes, out items))
                {
                    result.Bytes = bytes;
                    result.Files = items;
                }
                else
                {
                    result.Skipped = true;
                    result.SkipReason = "无法读取回收站大小";
                }
                return result;
            }

            var allowProgramFiles = string.Equals(rule.Id, "steam-caches", StringComparison.OrdinalIgnoreCase);

            foreach (var fixedFile in rule.FixedFiles)
            {
                options.Token.ThrowIfCancellationRequested();
                var path = CleanupPathGuard.Normalize(fixedFile);
                if (string.IsNullOrEmpty(path) || !File.Exists(CleanupPathGuard.ToExtendedPath(path)))
                {
                    continue;
                }
                string reason;
                if (CleanupPathGuard.IsForbidden(path, out reason))
                {
                    continue;
                }
                if (!CleanupPathGuard.IsSafeFile(path, options.SkipCloudPlaceholders, out reason))
                {
                    continue;
                }
                try
                {
                    var info = new FileInfo(CleanupPathGuard.ToExtendedPath(path));
                    result.Bytes += info.Length;
                    result.Files++;
                }
                catch
                {
                }
            }

            var roots = ResolveRoots(rule, options, allowProgramFiles);
            foreach (var root in roots)
            {
                options.Token.ThrowIfCancellationRequested();
                result.Roots.Add(root);
                var counter = 0L;
                var bytes = 0L;
                try
                {
                    Enumerate(rule, root, options, candidate =>
                    {
                        counter++;
                        bytes += candidate.Length;
                        if (progress != null && counter % 500 == 0)
                        {
                            progress.Report(new CleanupProgress
                            {
                                RuleId = rule.Id,
                                Message = string.Format("正在扫描 {0}：{1}", rule.Name, CleanupPathGuard.Normalize(root)),
                                Bytes = bytes
                            });
                        }
                    });
                    result.Files += (int)Math.Min(int.MaxValue, counter);
                    result.Bytes += bytes;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (string.IsNullOrEmpty(result.SkipReason))
                    {
                        result.SkipReason = ex.Message;
                    }
                }
            }

            if (result.Roots.Count == 0 && result.Files == 0)
            {
                result.Skipped = true;
                if (string.IsNullOrEmpty(result.SkipReason))
                {
                    result.SkipReason = "目录不存在";
                }
            }
            return result;
        }

        /// <summary>
        /// 解析规则目录：展开环境变量与 * 通配目录段，并逐个通过路径守卫。
        /// </summary>
        public static List<string> ResolveRoots(CleanupRule rule, CleanupOptions options, bool allowProgramFiles)
        {
            var roots = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var template in rule.Paths)
            {
                foreach (var expanded in ExpandWildcardDirectories(template))
                {
                    options.Token.ThrowIfCancellationRequested();
                    string reason;
                    string baseRoot;
                    if (rule.IsCustom)
                    {
                        baseRoot = Path.GetDirectoryName(expanded) ?? Path.GetPathRoot(expanded);
                    }
                    else
                    {
                        baseRoot = Path.GetPathRoot(expanded);
                    }
                    if (!CleanupPathGuard.ValidateRuleRoot(expanded, baseRoot, allowProgramFiles, out reason))
                    {
                        continue;
                    }
                    if (seen.Add(expanded))
                    {
                        roots.Add(expanded);
                    }
                }
            }
            return roots;
        }

        public static IEnumerable<string> ExpandWildcardDirectories(string template)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(template))
            {
                return result;
            }
            var expanded = Environment.ExpandEnvironmentVariables(template.Trim().Trim('"'));
            if (CleanupPathGuard.ContainsDotDot(expanded))
            {
                return result;
            }
            if (expanded.IndexOf('*') < 0 && expanded.IndexOf('?') < 0)
            {
                var single = CleanupPathGuard.Normalize(expanded);
                if (!string.IsNullOrEmpty(single) && Directory.Exists(CleanupPathGuard.ToExtendedPath(single)))
                {
                    result.Add(single);
                }
                return result;
            }

            try
            {
                var full = Path.GetFullPath(expanded);
                var root = Path.GetPathRoot(full);
                var rest = full.Substring(root.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                var current = new List<string> { root.TrimEnd('\\') };
                foreach (var segment in rest)
                {
                    var next = new List<string>();
                    if (segment.IndexOf('*') < 0 && segment.IndexOf('?') < 0)
                    {
                        foreach (var baseDir in current)
                        {
                            next.Add(Path.Combine(baseDir, segment));
                        }
                    }
                    else
                    {
                        foreach (var baseDir in current)
                        {
                            try
                            {
                                foreach (var dir in Directory.EnumerateDirectories(
                                    CleanupPathGuard.ToExtendedPath(baseDir), segment, SearchOption.TopDirectoryOnly))
                                {
                                    next.Add(CleanupPathGuard.Normalize(dir));
                                }
                            }
                            catch
                            {
                            }
                        }
                    }
                    current = next;
                    if (current.Count == 0)
                    {
                        break;
                    }
                }
                foreach (var dir in current)
                {
                    var normalized = CleanupPathGuard.Normalize(dir);
                    if (!string.IsNullOrEmpty(normalized) && Directory.Exists(CleanupPathGuard.ToExtendedPath(normalized)))
                    {
                        result.Add(normalized);
                    }
                }
            }
            catch
            {
            }
            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// 枚举规则根下的候选文件。回调只读统计，不保存全部文件列表。
        /// </summary>
        internal static void Enumerate(CleanupRule rule, string root, CleanupOptions options,
            Action<CleanupFileCandidate> onFile)
        {
            var cutoff = ComputeCutoff(rule, options);
            var files = new List<string>();
            if (!Directory.Exists(CleanupPathGuard.ToExtendedPath(root)))
            {
                return;
            }

            if (!rule.Recursive)
            {
                TryEnumerateTop(root, files);
            }
            else
            {
                var stack = new Stack<string>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    options.Token.ThrowIfCancellationRequested();
                    var dir = stack.Pop();
                    TryEnumerateTop(dir, files);
                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(
                            CleanupPathGuard.ToExtendedPath(dir), "*", SearchOption.TopDirectoryOnly))
                        {
                            var attributes = CleanupPathGuard.GetAttributes(sub);
                            if (attributes == (FileAttributes)(-1))
                            {
                                continue;
                            }
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                continue;
                            }
                            if (options.SkipCloudPlaceholders && CleanupPathGuard.IsCloudOrOffline(attributes))
                            {
                                continue;
                            }
                            stack.Push(CleanupPathGuard.Normalize(sub));
                        }
                    }
                    catch
                    {
                    }

                    if (files.Count >= 400)
                    {
                        FlushFiles(rule, root, cutoff, options, files, onFile);
                    }
                }
            }
            FlushFiles(rule, root, cutoff, options, files, onFile);
        }

        private static void TryEnumerateTop(string dir, List<string> files)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(
                    CleanupPathGuard.ToExtendedPath(dir), "*", SearchOption.TopDirectoryOnly))
                {
                    files.Add(file);
                }
            }
            catch
            {
            }
        }

        private static void FlushFiles(CleanupRule rule, string root, DateTime? cutoff, CleanupOptions options,
            List<string> files, Action<CleanupFileCandidate> onFile)
        {
            if (files.Count == 0)
            {
                return;
            }
            var normalizedRoot = CleanupPathGuard.Normalize(root);
            foreach (var raw in files)
            {
                options.Token.ThrowIfCancellationRequested();
                var path = CleanupPathGuard.Normalize(raw);
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }
                string relative;
                if (path.Length > normalizedRoot.Length)
                {
                    relative = path.Substring(normalizedRoot.Length).TrimStart('\\');
                }
                else
                {
                    relative = Path.GetFileName(path);
                }
                var name = Path.GetFileName(path);
                if (rule.Includes.Count > 0 &&
                    !GlobMatcher.IsMatch(name, rule.Includes) &&
                    !GlobMatcher.IsMatch(relative, rule.Includes))
                {
                    continue;
                }
                if (rule.Excludes.Count > 0 &&
                    (GlobMatcher.IsMatch(name, rule.Excludes) || GlobMatcher.IsMatch(relative, rule.Excludes)))
                {
                    continue;
                }

                long length;
                DateTime lastWrite;
                try
                {
                    var info = new FileInfo(CleanupPathGuard.ToExtendedPath(path));
                    length = info.Length;
                    lastWrite = info.LastWriteTimeUtc;
                    if (cutoff.HasValue)
                    {
                        var created = info.CreationTimeUtc;
                        var effective = lastWrite > created ? lastWrite : created;
                        if (effective > cutoff.Value)
                        {
                            continue;
                        }
                    }
                }
                catch
                {
                    continue;
                }

                string reason;
                if (!CleanupPathGuard.IsSafeFile(path, options.SkipCloudPlaceholders, out reason))
                {
                    continue;
                }
                if (!CleanupPathGuard.ValidateDeletePath(path, normalizedRoot, out reason))
                {
                    continue;
                }

                onFile(new CleanupFileCandidate
                {
                    Path = path,
                    Root = normalizedRoot,
                    Length = length,
                    LastWriteUtc = lastWrite
                });
            }
            files.Clear();
        }

        public static DateTime? ComputeCutoff(CleanupRule rule, CleanupOptions options)
        {
            var hours = rule.MaxAgeHours.HasValue ? rule.MaxAgeHours.Value : options.MinAgeHours;
            if (hours <= 0)
            {
                return null;
            }
            return DateTime.UtcNow.AddHours(-hours);
        }
    }
}
