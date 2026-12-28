using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// 清理执行器（移植 BitBroom CleaningEngine 的清理阶段）。
    /// 扫描阶段只统计；清理阶段重新枚举并对每个候选执行路径守卫二次校验。
    /// </summary>
    public static class CleanupEngine
    {
        private const int RecycleBatchCount = 120;
        private const int RecycleBatchPathLength = 24000;

        public static CleanupResult Clean(IEnumerable<CleanupRule> rules, CleanupOptions options, DeleteMode mode,
            IProgress<CleanupProgress> progress)
        {
            var list = (rules ?? Enumerable.Empty<CleanupRule>()).Where(x => x != null).ToList();
            var result = new CleanupResult { Mode = mode };
            var index = 0;
            foreach (var rule in list)
            {
                options.Token.ThrowIfCancellationRequested();
                if (progress != null)
                {
                    progress.Report(new CleanupProgress
                    {
                        RuleId = rule.Id,
                        Message = (mode == DeleteMode.Simulate ? "正在模拟：" : "正在清理：") + rule.Name,
                        Completed = index,
                        Total = list.Count,
                        Bytes = result.DeletedBytes
                    });
                }

                try
                {
                    if (rule.Action == CleanupAction.EmptyRecycleBin)
                    {
                        CleanRecycleBin(result, mode);
                    }
                    else
                    {
                        CleanRule(rule, options, mode, result, progress);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AddError(result, rule.Name + "：" + ex.Message);
                }
                index++;
            }

            if (progress != null)
            {
                progress.Report(new CleanupProgress
                {
                    Message = mode == DeleteMode.Simulate ? "模拟完成" : "清理完成",
                    Completed = list.Count,
                    Total = list.Count,
                    Bytes = result.DeletedBytes
                });
            }

            result.LogPath = WriteLog(list, mode, result);
            return result;
        }

        private static void CleanRecycleBin(CleanupResult result, DeleteMode mode)
        {
            long bytes;
            int items;
            CleanupNative.TryGetRecycleBinSize(out bytes, out items);
            if (mode == DeleteMode.Simulate)
            {
                result.DeletedBytes += bytes;
                result.DeletedFiles += items;
                return;
            }

            string error;
            if (!CleanupNative.EmptyRecycleBin(out error))
            {
                AddError(result, error);
                return;
            }
            result.DeletedBytes += bytes;
            result.DeletedFiles += items;
            result.RecycledFiles += items;
        }

        private static void CleanRule(CleanupRule rule, CleanupOptions options, DeleteMode mode,
            CleanupResult result, IProgress<CleanupProgress> progress)
        {
            var allowProgramFiles = string.Equals(rule.Id, "steam-caches", StringComparison.OrdinalIgnoreCase);

            foreach (var fixedFile in rule.FixedFiles)
            {
                options.Token.ThrowIfCancellationRequested();
                var path = CleanupPathGuard.Normalize(fixedFile);
                if (string.IsNullOrEmpty(path))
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
                var length = SafeLength(path);
                if (mode == DeleteMode.Simulate)
                {
                    result.DeletedBytes += length;
                    result.DeletedFiles++;
                    continue;
                }
                DeleteOne(path, length, mode, result);
            }

            var roots = CleanupScanner.ResolveRoots(rule, options, allowProgramFiles);
            foreach (var root in roots)
            {
                options.Token.ThrowIfCancellationRequested();
                string rootReason;
                var baseRoot = rule.IsCustom ? Path.GetDirectoryName(root) : Path.GetPathRoot(root);
                if (!CleanupPathGuard.ValidateRuleRoot(root, baseRoot, allowProgramFiles, out rootReason))
                {
                    AddError(result, rootReason + "：" + root);
                    continue;
                }

                var batch = new List<CleanupFileCandidate>();
                var batchLength = 0;
                Action<CleanupFileCandidate> handler = candidate =>
                {
                    options.Token.ThrowIfCancellationRequested();
                    string reason;
                    if (!CleanupPathGuard.ValidateDeletePath(candidate.Path, root, out reason))
                    {
                        return;
                    }
                    if (!CleanupPathGuard.IsSafeFile(candidate.Path, options.SkipCloudPlaceholders, out reason))
                    {
                        return;
                    }

                    if (mode == DeleteMode.Simulate)
                    {
                        result.DeletedBytes += candidate.Length;
                        result.DeletedFiles++;
                        ReportProgress(progress, rule, result, candidate.Length);
                        return;
                    }

                    if (mode == DeleteMode.Permanent)
                    {
                        DeleteOne(candidate.Path, candidate.Length, mode, result);
                        ReportProgress(progress, rule, result, candidate.Length);
                        return;
                    }

                    batch.Add(candidate);
                    batchLength += candidate.Path.Length + 1;
                    if (batch.Count >= RecycleBatchCount || batchLength >= RecycleBatchPathLength)
                    {
                        FlushRecycle(batch, result);
                        batch.Clear();
                        batchLength = 0;
                    }
                    ReportProgress(progress, rule, result, candidate.Length);
                };

                CleanupScanner.Enumerate(rule, root, options, handler);
                if (batch.Count > 0)
                {
                    FlushRecycle(batch, result);
                    batch.Clear();
                }

                if (mode != DeleteMode.Simulate && rule.DeleteEmptyFolders)
                {
                    RemoveEmptyFolders(root, options, result);
                }
            }
        }

        private static void FlushRecycle(List<CleanupFileCandidate> batch, CleanupResult result)
        {
            if (batch.Count == 0)
            {
                return;
            }
            string error;
            var succeeded = CleanupNative.MoveToRecycleBin(batch.Select(x => x.Path).ToList(), out error);
            foreach (var candidate in batch)
            {
                var exists = File.Exists(CleanupPathGuard.ToExtendedPath(candidate.Path));
                if (!exists)
                {
                    result.DeletedBytes += candidate.Length;
                    result.DeletedFiles++;
                    result.RecycledFiles++;
                }
                else
                {
                    result.FailedFiles++;
                    if (!string.IsNullOrEmpty(error) && result.Errors.Count < 100)
                    {
                        result.Errors.Add("占用或无法回收：" + candidate.Path + "（" + error + "）");
                    }
                }
            }
            if (!succeeded && string.IsNullOrEmpty(error))
            {
                // 已被逐个存在性复核，无需额外处理
            }
        }

        private static void DeleteOne(string path, long length, DeleteMode mode, CleanupResult result)
        {
            if (mode == DeleteMode.RecycleBin)
            {
                string recycleError;
                CleanupNative.MoveToRecycleBin(new[] { path }, out recycleError);
                if (!File.Exists(CleanupPathGuard.ToExtendedPath(path)))
                {
                    result.DeletedBytes += length;
                    result.DeletedFiles++;
                    result.RecycledFiles++;
                }
                else
                {
                    result.FailedFiles++;
                    if (!string.IsNullOrEmpty(recycleError))
                    {
                        AddError(result, "占用或无法回收：" + path + "（" + recycleError + "）");
                    }
                }
                return;
            }

            string error;
            if (CleanupNative.DeletePermanent(path, out error))
            {
                result.DeletedBytes += length;
                result.DeletedFiles++;
            }
            else
            {
                result.FailedFiles++;
                if (!string.IsNullOrEmpty(error))
                {
                    AddError(result, "删除失败：" + path + "（" + error + "）");
                }
            }
        }

        private static void RemoveEmptyFolders(string root, CleanupOptions options, CleanupResult result)
        {
            try
            {
                var all = new List<string>();
                foreach (var dir in Directory.EnumerateDirectories(
                    CleanupPathGuard.ToExtendedPath(root), "*", SearchOption.AllDirectories))
                {
                    options.Token.ThrowIfCancellationRequested();
                    all.Add(CleanupPathGuard.Normalize(dir));
                }
                foreach (var dir in all.OrderByDescending(x => x.Length))
                {
                    try
                    {
                        var extended = CleanupPathGuard.ToExtendedPath(dir);
                        if (!Directory.EnumerateFileSystemEntries(extended).Any())
                        {
                            Directory.Delete(extended, false);
                            result.RemovedFolders++;
                        }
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

        private static void ReportProgress(IProgress<CleanupProgress> progress, CleanupRule rule,
            CleanupResult result, long lastLength)
        {
            if (progress == null || result.DeletedFiles % 100 != 0)
            {
                return;
            }
            progress.Report(new CleanupProgress
            {
                RuleId = rule.Id,
                Message = "已处理 " + result.DeletedFiles.ToString("N0", CultureInfo.CurrentCulture) + " 个文件",
                Bytes = result.DeletedBytes
            });
        }

        private static long SafeLength(string path)
        {
            try
            {
                return new FileInfo(CleanupPathGuard.ToExtendedPath(path)).Length;
            }
            catch
            {
                return 0;
            }
        }

        private static void AddError(CleanupResult result, string message)
        {
            if (result.Errors.Count < 100)
            {
                result.Errors.Add(message);
            }
        }

        private static string WriteLog(IEnumerable<CleanupRule> rules, DeleteMode mode, CleanupResult result)
        {
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SmartSQL");
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                var logPath = Path.Combine(dir, "cleanup-log.jsonl");
                var line = JsonConvert.SerializeObject(new
                {
                    ts = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    mode = mode.ToString(),
                    bytes = result.DeletedBytes,
                    files = result.DeletedFiles,
                    failed = result.FailedFiles,
                    folders = result.RemovedFolders,
                    rules = rules.Select(x => x.Id).ToArray(),
                    errors = result.Errors.Take(20).ToArray()
                });
                File.AppendAllText(logPath, line + Environment.NewLine, new UTF8Encoding(false));
                return logPath;
            }
            catch
            {
                return null;
            }
        }
    }
}
