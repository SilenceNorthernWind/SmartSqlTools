using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SQLite;
using SmartSqlTools.Framework.SqliteModel;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 文件索引根目录与数据库写入。参考 Everything 的全盘索引：默认索引所有本地固定磁盘，
    /// 也支持用分号配置多个目录。写库使用独立连接，避免长时间占用 UI 线程。
    /// </summary>
    public static class ToolsIndexService
    {
        public static string NormalizeRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }
            var text = Environment.ExpandEnvironmentVariables(path.Trim());
            // "C:" 是盘符相对路径，用户意图通常是整个盘符
            if (text.Length == 2 && text[1] == ':')
            {
                text += "\\";
            }
            var full = Path.GetFullPath(text);
            // 盘符根目录保留尾部分隔符，MFT 只接受 C:\ 形式
            if (full.Length == 3 && full[1] == ':' && (full[2] == '\\' || full[2] == '/'))
            {
                return full.Substring(0, 2) + "\\";
            }
            return full.TrimEnd('\\', '/');
        }

        public static List<string> GetFileRoots(Tools3000Config config)
        {
            var roots = new List<string>();
            if (config != null && config.IndexAllDrives)
            {
                try
                {
                    foreach (var drive in DriveInfo.GetDrives())
                    {
                        try
                        {
                            if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                            {
                                var root = NormalizeRoot(drive.RootDirectory.FullName);
                                if (!string.IsNullOrEmpty(root) && !roots.Contains(root, StringComparer.OrdinalIgnoreCase))
                                {
                                    roots.Add(root);
                                }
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
                return roots;
            }

            var raw = config == null ? string.Empty : (config.FileIndexRoot ?? string.Empty);
            foreach (var part in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var root = NormalizeRoot(part);
                    if (!string.IsNullOrEmpty(root) && Directory.Exists(root) &&
                        !roots.Contains(root, StringComparer.OrdinalIgnoreCase))
                    {
                        roots.Add(root);
                    }
                }
                catch
                {
                }
            }
            return roots;
        }

        public static bool NeedsAutoRefresh(Tools3000Config config)
        {
            if (config == null || !config.AutoIndexOnStartup)
            {
                return false;
            }
            if (config.LastIndexTime == default(DateTime))
            {
                return true;
            }
            var hours = Math.Max(1, config.AutoIndexHours);
            return (DateTime.Now - config.LastIndexTime).TotalHours >= hours;
        }

        public static int Count(string dbPath, string kind)
        {
            try
            {
                using (var connection = new SQLiteConnection(dbPath))
                {
                    TrySetBusyTimeout(connection);
                    return connection.ExecuteScalar<int>(
                        "SELECT COUNT(1) FROM ToolsIndexItem WHERE Kind = ?", kind);
                }
            }
            catch
            {
                return 0;
            }
        }

        public static void ReplaceRoot(string dbPath, string kind, string root,
            List<ToolsIndexItem> items, Action<string> progress, CancellationToken token)
        {
            using (var connection = new SQLiteConnection(dbPath))
            {
                TrySetBusyTimeout(connection);
                connection.Execute("DELETE FROM ToolsIndexItem WHERE Kind = ? AND RootPath = ?", kind, root);
                if (items == null || items.Count == 0)
                {
                    return;
                }
                var done = 0;
                foreach (var chunk in Chunk(items, 1000))
                {
                    token.ThrowIfCancellationRequested();
                    connection.InsertAll(chunk);
                    done += chunk.Count;
                    if (done % 10000 == 0)
                    {
                        progress?.Invoke($"正在写入索引 {done}/{items.Count}...");
                    }
                }
                progress?.Invoke($"已写入 {items.Count} 条索引");
            }
        }

        /// <summary>
        /// 删除不在当前根目录列表中的旧索引，避免磁盘移除或目录变更后残留。
        /// </summary>
        public static void PruneRoots(string dbPath, string kind, List<string> roots)
        {
            try
            {
                using (var connection = new SQLiteConnection(dbPath))
                {
                    TrySetBusyTimeout(connection);
                    if (roots == null || roots.Count == 0)
                    {
                        connection.Execute("DELETE FROM ToolsIndexItem WHERE Kind = ?", kind);
                        return;
                    }
                    var placeholders = string.Join(",", Enumerable.Repeat("?", roots.Count));
                    var args = new object[roots.Count];
                    for (var i = 0; i < roots.Count; i++)
                    {
                        args[i] = roots[i];
                    }
                    connection.Execute(
                        "DELETE FROM ToolsIndexItem WHERE Kind = ? AND (RootPath IS NULL OR RootPath NOT IN (" + placeholders + "))",
                        new object[] { kind }.Concat(args).ToArray());
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// PRAGMA 赋值会返回一行，sqlite-net 的 Execute 会抛 SQLiteException(Row)，
        /// 但设置已在 Step 时生效，忽略异常继续执行即可。
        /// </summary>
        private static void TrySetBusyTimeout(SQLiteConnection connection)
        {
            try
            {
                connection.Execute("PRAGMA busy_timeout=8000");
            }
            catch
            {
            }
        }

        private static IEnumerable<List<T>> Chunk<T>(List<T> source, int size)
        {
            for (var i = 0; i < source.Count; i += size)
            {
                yield return source.GetRange(i, Math.Min(size, source.Count - i));
            }
        }
    }
}
