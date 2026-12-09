using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SmartSqlTools.Framework.SqliteModel;

namespace SmartSqlTools.Tools3000
{
    public sealed class IndexResult
    {
        public List<ToolsIndexItem> Items { get; set; } = new List<ToolsIndexItem>();
        public string Mode { get; set; } = "目录扫描";
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>
    /// 文件 / 截图索引：优先 MFT（盘符根目录 + 管理员），否则目录扫描。
    /// </summary>
    public static class ToolsFileIndexer
    {
        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(
            new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff" },
            StringComparer.OrdinalIgnoreCase);

        private const int MaxFiles = 200000;

        public static IndexResult Index(string rootPath, string kind, bool useMft,
            Action<string> progress, CancellationToken token)
        {
            var result = new IndexResult();
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                throw new DirectoryNotFoundException($"目录不存在：{rootPath}");
            }

            var root = Path.GetFullPath(rootPath).TrimEnd('\\');
            var items = new List<ToolsIndexItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var isScreenshot = string.Equals(kind, "Screenshot", StringComparison.OrdinalIgnoreCase);

            var mftUsed = false;
            if (useMft)
            {
                progress?.Invoke("正在尝试读取 MFT（需要管理员权限）...");
                if (MftEnumerator.TryEnumerate(root, out var mftEntries, out var mftError))
                {
                    mftUsed = true;
                    result.Message = $"MFT 枚举完成，共 {mftEntries.Count} 个文件";
                    result.Mode = "MFT";
                    var added = 0;
                    foreach (var entry in mftEntries)
                    {
                        token.ThrowIfCancellationRequested();
                        if (isScreenshot && !ImageExtensions.Contains(Path.GetExtension(entry.FullPath)))
                        {
                            continue;
                        }
                        if (!seen.Add(entry.FullPath))
                        {
                            continue;
                        }
                        items.Add(CreateItem(root, kind, entry.FullPath, 0, entry.ModifiedTime));
                        added++;
                        if (added % 1000 == 0)
                        {
                            progress?.Invoke($"MFT 已收集 {added} 个文件...");
                        }
                        if (items.Count >= MaxFiles)
                        {
                            break;
                        }
                    }
                }
                else
                {
                    result.Message = $"MFT 不可用（{mftError}），已回落到目录扫描";
                }
            }

            if (!mftUsed)
            {
                result.Mode = "目录扫描";
                ScanDirectory(root, isScreenshot, items, seen, progress, token);
            }

            result.Items = items;
            result.Message = string.IsNullOrEmpty(result.Message)
                ? $"{result.Mode} 完成，共 {items.Count} 个文件"
                : $"{result.Message}；最终保留 {items.Count} 个文件";
            return result;
        }

        private static void ScanDirectory(string root, bool isScreenshot, List<ToolsIndexItem> items,
            HashSet<string> seen, Action<string> progress, CancellationToken token)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            var scannedDirs = 0;

            while (stack.Count > 0 && items.Count < MaxFiles)
            {
                token.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                scannedDirs++;
                if (scannedDirs % 50 == 0)
                {
                    progress?.Invoke($"正在扫描：{dir}（已收集 {items.Count} 个文件）");
                }

                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        token.ThrowIfCancellationRequested();
                        if (isScreenshot && !ImageExtensions.Contains(Path.GetExtension(file)))
                        {
                            continue;
                        }

                        FileInfo info;
                        try
                        {
                            info = new FileInfo(file);
                            if (!info.Exists)
                            {
                                continue;
                            }
                            // 文件索引跳过隐藏 / 系统文件，截图索引保留
                            if (!isScreenshot &&
                                (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                            {
                                continue;
                            }
                        }
                        catch
                        {
                            continue;
                        }

                        if (!seen.Add(info.FullName))
                        {
                            continue;
                        }
                        items.Add(CreateItem(root, isScreenshot ? "Screenshot" : "File",
                            info.FullName, info.Length, info.LastWriteTime));
                        if (items.Count >= MaxFiles)
                        {
                            break;
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    // 跳过无权访问目录
                }
                catch (DirectoryNotFoundException)
                {
                }
                catch (IOException)
                {
                }

                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        try
                        {
                            var attrs = File.GetAttributes(sub);
                            if ((attrs & FileAttributes.ReparsePoint) != 0)
                            {
                                continue;
                            }
                        }
                        catch
                        {
                            continue;
                        }
                        stack.Push(sub);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                }
                catch (DirectoryNotFoundException)
                {
                }
                catch (IOException)
                {
                }
            }
        }

        private static ToolsIndexItem CreateItem(string root, string kind, string fullPath, long size, DateTime modified)
        {
            return new ToolsIndexItem
            {
                Kind = kind,
                RootPath = root,
                FullPath = fullPath,
                FileName = Path.GetFileName(fullPath),
                Extension = Path.GetExtension(fullPath),
                Size = size,
                ModifiedTime = modified == default(DateTime) ? DateTime.MinValue : modified,
                CreateTime = DateTime.Now
            };
        }
    }
}
