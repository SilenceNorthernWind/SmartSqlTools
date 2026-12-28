using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// 磁盘分析（移植 BitBroom DiskAnalyzer）：
    /// 迭代 DFS、跳过重解析点与云占位文件，统计 Top 100 大文件（≥16MiB）与 Top 30 扩展名。
    /// </summary>
    public static class DiskAnalyzer
    {
        public const long MinLargeFileBytes = 16L * 1024 * 1024;

        public static DiskAnalysisResult Analyze(IList<string> roots, CancellationToken token, Action<string> status)
        {
            var result = new DiskAnalysisResult();
            var top = new List<LargeFileItem>(128);
            var types = new Dictionary<string, FileTypeSummary>(StringComparer.OrdinalIgnoreCase);
            var dirCount = 0L;

            foreach (var rawRoot in roots ?? new List<string>())
            {
                var root = CleanupPathGuard.Normalize(rawRoot);
                if (string.IsNullOrEmpty(root) || !Directory.Exists(CleanupPathGuard.ToExtendedPath(root)))
                {
                    continue;
                }
                var stack = new Stack<string>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var dir = stack.Pop();
                    dirCount++;
                    if (status != null && dirCount % 300 == 0)
                    {
                        status(string.Format("已遍历 {0:N0} 个目录，累计 {1}", dirCount, ByteSize.Format(result.TotalBytes)));
                    }

                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(
                            CleanupPathGuard.ToExtendedPath(dir), "*", SearchOption.TopDirectoryOnly))
                        {
                            token.ThrowIfCancellationRequested();
                            var path = CleanupPathGuard.Normalize(file);
                            if (string.IsNullOrEmpty(path))
                            {
                                continue;
                            }
                            var attributes = CleanupPathGuard.GetAttributes(path);
                            if (attributes == (FileAttributes)(-1))
                            {
                                result.ErrorCount++;
                                continue;
                            }
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                continue;
                            }
                            if (CleanupPathGuard.IsCloudOrOffline(attributes))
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
                            }
                            catch
                            {
                                result.ErrorCount++;
                                continue;
                            }

                            result.TotalBytes += length;
                            result.TotalFiles++;

                            var extension = Path.GetExtension(path);
                            if (string.IsNullOrEmpty(extension))
                            {
                                extension = "(无扩展名)";
                            }
                            extension = extension.ToLowerInvariant();
                            FileTypeSummary type;
                            if (!types.TryGetValue(extension, out type))
                            {
                                type = new FileTypeSummary { Extension = extension };
                                types[extension] = type;
                            }
                            type.Count++;
                            type.TotalBytes += length;

                            if (length >= MinLargeFileBytes)
                            {
                                top.Add(new LargeFileItem { Path = path, Size = length, LastWriteUtc = lastWrite });
                                if (top.Count > 120)
                                {
                                    top.Sort((a, b) => b.Size.CompareTo(a.Size));
                                    top.RemoveRange(100, top.Count - 100);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        result.ErrorCount++;
                    }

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
                            if (CleanupPathGuard.IsCloudOrOffline(attributes))
                            {
                                continue;
                            }
                            var normalized = CleanupPathGuard.Normalize(sub);
                            if (!string.IsNullOrEmpty(normalized))
                            {
                                // 回收站与系统卷信息对用户没有分析意义
                                if (normalized.EndsWith("\\$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                                    normalized.EndsWith("\\System Volume Information", StringComparison.OrdinalIgnoreCase))
                                {
                                    continue;
                                }
                                stack.Push(normalized);
                            }
                        }
                    }
                    catch
                    {
                        result.ErrorCount++;
                    }
                }
            }

            top.Sort((a, b) => b.Size.CompareTo(a.Size));
            result.TopFiles = top.Take(100).ToList();
            result.Types = types.Values
                .OrderByDescending(x => x.TotalBytes)
                .Take(30)
                .ToList();
            if (status != null)
            {
                status(string.Format("分析完成：{0:N0} 个文件，{1}", result.TotalFiles, ByteSize.Format(result.TotalBytes)));
            }
            return result;
        }
    }
}
