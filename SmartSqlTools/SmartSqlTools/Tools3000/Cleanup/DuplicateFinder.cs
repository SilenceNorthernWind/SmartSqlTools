using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// 重复文件查找（移植 BitBroom DuplicateFinder）：
    /// 先按大小分组，再比较前 128KiB 的 SHA-256，超过 128KiB 再算完整 SHA-256。
    /// 删除只允许回收站，且强制保留每组第一个文件。
    /// </summary>
    public static class DuplicateFinder
    {
        private const int HeadBytes = 128 * 1024;
        private const int MaxGroups = 2000;

        public static DuplicateScanResult Find(IList<string> roots, long minSizeBytes,
            CancellationToken token, Action<string> status)
        {
            var result = new DuplicateScanResult();
            var bySize = new Dictionary<long, List<DuplicateFile>>();
            var skipRoots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            }.Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(CleanupPathGuard.Normalize)
                .Where(x => !string.IsNullOrEmpty(x))
                .ToArray();

            foreach (var rawRoot in roots ?? new List<string>())
            {
                var root = CleanupPathGuard.Normalize(rawRoot);
                if (string.IsNullOrEmpty(root) || !Directory.Exists(CleanupPathGuard.ToExtendedPath(root)))
                {
                    continue;
                }
                result.Roots.Add(root);
                var stack = new Stack<string>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var dir = stack.Pop();
                    if (skipRoots.Any(x => CleanupPathGuard.IsUnderOrEqual(dir, x)))
                    {
                        continue;
                    }
                    if (dir.EndsWith("\\$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                        dir.EndsWith("\\System Volume Information", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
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
                            if (attributes == (FileAttributes)(-1) ||
                                (attributes & FileAttributes.ReparsePoint) != 0 ||
                                CleanupPathGuard.IsCloudOrOffline(attributes))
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
                                continue;
                            }
                            if (length <= 0 || length < minSizeBytes)
                            {
                                continue;
                            }
                            result.ScannedFiles++;

                            List<DuplicateFile> group;
                            if (!bySize.TryGetValue(length, out group))
                            {
                                group = new List<DuplicateFile>();
                                bySize[length] = group;
                            }
                            group.Add(new DuplicateFile { Path = path, Size = length, LastWriteUtc = lastWrite });

                            if (result.ScannedFiles % 500 == 0 && status != null)
                            {
                                status(string.Format("已扫描 {0:N0} 个文件，发现 {1:N0} 个同大小候选",
                                    result.ScannedFiles, bySize.Values.Count(x => x.Count > 1)));
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                    }

                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(
                            CleanupPathGuard.ToExtendedPath(dir), "*", SearchOption.TopDirectoryOnly))
                        {
                            var attributes = CleanupPathGuard.GetAttributes(sub);
                            if (attributes == (FileAttributes)(-1) ||
                                (attributes & FileAttributes.ReparsePoint) != 0 ||
                                CleanupPathGuard.IsCloudOrOffline(attributes))
                            {
                                continue;
                            }
                            var normalized = CleanupPathGuard.Normalize(sub);
                            if (!string.IsNullOrEmpty(normalized))
                            {
                                stack.Push(normalized);
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            var sizeGroups = bySize.Where(x => x.Value.Count > 1)
                .OrderByDescending(x => x.Key * (x.Value.Count - 1))
                .ToList();

            foreach (var sizeGroup in sizeGroups)
            {
                token.ThrowIfCancellationRequested();
                var candidates = sizeGroup.Value;
                Dictionary<string, List<DuplicateFile>> byHead = null;
                if (candidates.Count > 1 && sizeGroup.Key > 1)
                {
                    byHead = new Dictionary<string, List<DuplicateFile>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var candidate in candidates)
                    {
                        var hash = ComputeHash(candidate.Path, sizeGroup.Key > HeadBytes ? HeadBytes : sizeGroup.Key);
                        if (hash == null)
                        {
                            continue;
                        }
                        List<DuplicateFile> bucket;
                        if (!byHead.TryGetValue(hash, out bucket))
                        {
                            bucket = new List<DuplicateFile>();
                            byHead[hash] = bucket;
                        }
                        bucket.Add(candidate);
                    }
                }
                else
                {
                    byHead = new Dictionary<string, List<DuplicateFile>>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "small", candidates }
                    };
                }

                foreach (var headGroup in byHead.Values.Where(x => x.Count > 1))
                {
                    token.ThrowIfCancellationRequested();
                    List<List<DuplicateFile>> finalGroups;
                    if (sizeGroup.Key <= HeadBytes)
                    {
                        finalGroups = new List<List<DuplicateFile>> { headGroup };
                    }
                    else
                    {
                        var byFull = new Dictionary<string, List<DuplicateFile>>(StringComparer.OrdinalIgnoreCase);
                        foreach (var candidate in headGroup)
                        {
                            var hash = ComputeHash(candidate.Path, sizeGroup.Key);
                            if (hash == null)
                            {
                                continue;
                            }
                            List<DuplicateFile> bucket;
                            if (!byFull.TryGetValue(hash, out bucket))
                            {
                                bucket = new List<DuplicateFile>();
                                byFull[hash] = bucket;
                            }
                            bucket.Add(candidate);
                        }
                        finalGroups = byFull.Values.Where(x => x.Count > 1).ToList();
                    }

                    foreach (var group in finalGroups)
                    {
                        var duplicateGroup = new DuplicateGroup
                        {
                            Size = sizeGroup.Key,
                            Files = group.OrderBy(x => x.Path.Length).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList()
                        };
                        result.Groups.Add(duplicateGroup);
                    }
                    if (result.Groups.Count >= MaxGroups)
                    {
                        break;
                    }
                }
                if (result.Groups.Count >= MaxGroups)
                {
                    break;
                }
            }

            result.Groups = result.Groups.OrderByDescending(x => x.WastedBytes).ToList();
            result.WastedBytes = result.Groups.Sum(x => x.WastedBytes);
            if (status != null)
            {
                status(string.Format("查重完成：{0:N0} 组，可释放 {1}", result.Groups.Count, ByteSize.Format(result.WastedBytes)));
            }
            return result;
        }

        /// <summary>
        /// 删除重复文件：强制保留每组第一个文件；只允许回收站或模拟。
        /// </summary>
        public static CleanupResult DeleteDuplicates(IEnumerable<DuplicateGroup> groups, DeleteMode mode)
        {
            var result = new CleanupResult { Mode = mode };
            foreach (var group in groups ?? Enumerable.Empty<DuplicateGroup>())
            {
                var files = group.Files ?? new List<DuplicateFile>();
                if (files.Count <= 1)
                {
                    continue;
                }
                foreach (var file in files.Skip(1))
                {
                    string reason;
                    if (CleanupPathGuard.IsForbidden(file.Path, out reason))
                    {
                        continue;
                    }
                    if (!CleanupPathGuard.IsSafeFile(file.Path, true, out reason))
                    {
                        continue;
                    }
                    if (mode == DeleteMode.Simulate)
                    {
                        result.DeletedBytes += file.Size;
                        result.DeletedFiles++;
                        continue;
                    }

                    string error;
                    CleanupNative.MoveToRecycleBin(new[] { file.Path }, out error);
                    if (!File.Exists(CleanupPathGuard.ToExtendedPath(file.Path)))
                    {
                        result.DeletedBytes += file.Size;
                        result.DeletedFiles++;
                        result.RecycledFiles++;
                    }
                    else
                    {
                        result.FailedFiles++;
                        if (!string.IsNullOrEmpty(error) && result.Errors.Count < 100)
                        {
                            result.Errors.Add(file.Path + "：" + error);
                        }
                    }
                }
            }
            return result;
        }

        private static string ComputeHash(string path, long maxBytes)
        {
            try
            {
                using (var sha = SHA256.Create())
                using (var stream = new FileStream(CleanupPathGuard.ToExtendedPath(path), FileMode.Open,
                    FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.SequentialScan))
                {
                    var buffer = new byte[64 * 1024];
                    var remaining = maxBytes;
                    while (remaining > 0)
                    {
                        var toRead = (int)Math.Min(buffer.Length, remaining);
                        var read = stream.Read(buffer, 0, toRead);
                        if (read <= 0)
                        {
                            break;
                        }
                        sha.TransformBlock(buffer, 0, read, null, 0);
                        remaining -= read;
                    }
                    sha.TransformFinalBlock(buffer, 0, 0);
                    return BitConverter.ToString(sha.Hash).Replace("-", string.Empty);
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
