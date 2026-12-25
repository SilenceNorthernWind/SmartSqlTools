using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SQLite;
using SmartSqlTools.Framework.SqliteModel;

namespace SmartSqlTools.Tools3000.Search
{
    /// <summary>
    /// 启动器共享的文件索引缓存（Everything 式即时搜索）。
    /// 首次打开启动器时在后台加载，索引更新后 Invalidate，下次打开自动重载。
    /// </summary>
    public static class LauncherFileCache
    {
        private const int MaxItems = 300000;
        private static readonly object Sync = new object();
        private static readonly List<Action<List<LauncherItem>>> Callbacks =
            new List<Action<List<LauncherItem>>>();

        private static List<LauncherItem> _items;
        private static bool _loading;
        private static int _version;

        public static int Count
        {
            get
            {
                lock (Sync)
                {
                    return _items == null ? 0 : _items.Count;
                }
            }
        }

        public static bool IsLoaded
        {
            get
            {
                lock (Sync)
                {
                    return _items != null;
                }
            }
        }

        public static bool IsLoading
        {
            get
            {
                lock (Sync)
                {
                    return _loading;
                }
            }
        }

        /// <summary>
        /// 已加载的快照；未加载返回 null。列表本身只读使用。
        /// </summary>
        public static List<LauncherItem> Snapshot()
        {
            lock (Sync)
            {
                return _items;
            }
        }

        /// <summary>
        /// 索引文件更新后调用，下一次搜索会重新读取数据库。
        /// </summary>
        public static void Invalidate()
        {
            lock (Sync)
            {
                _items = null;
                _version++;
            }
        }

        /// <summary>
        /// 确保缓存已加载。completed 在后台线程回调，调用方需自行切回 UI 线程。
        /// </summary>
        public static void EnsureAsync(string dbPath, Action<List<LauncherItem>> completed)
        {
            List<LauncherItem> ready;
            int version;
            lock (Sync)
            {
                ready = _items;
                if (ready != null)
                {
                    version = _version;
                }
                else
                {
                    if (completed != null)
                    {
                        Callbacks.Add(completed);
                    }
                    if (_loading)
                    {
                        return;
                    }
                    _loading = true;
                    version = _version;
                }
            }

            if (ready != null)
            {
                completed?.Invoke(ready);
                return;
            }

            Task.Run(() => Load(dbPath, version));
        }

        private static void Load(string dbPath, int version)
        {
            List<LauncherItem> items;
            try
            {
                items = LoadCore(dbPath);
            }
            catch
            {
                items = new List<LauncherItem>();
            }

            Action<List<LauncherItem>>[] callbacks;
            List<LauncherItem> result;
            lock (Sync)
            {
                _loading = false;
                if (version != _version)
                {
                    // 加载期间索引被更新：丢弃旧结果，用当前版本重新加载。
                    _loading = true;
                    var nextVersion = _version;
                    Task.Run(() => Load(dbPath, nextVersion));
                    return;
                }
                _items = items;
                result = items;
                callbacks = Callbacks.ToArray();
                Callbacks.Clear();
            }

            foreach (var callback in callbacks)
            {
                try
                {
                    callback(result);
                }
                catch
                {
                }
            }
        }

        private static List<LauncherItem> LoadCore(string dbPath)
        {
            var result = new List<LauncherItem>();
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                return result;
            }

            using (var connection = new SQLiteConnection(dbPath))
            {
                // PRAGMA 赋值语句会返回一行，sqlite-net 的 Execute 会抛 "Row"，忽略即可。
                try { connection.Execute("PRAGMA busy_timeout=8000"); } catch { }
                var rows = connection.Query<ToolsIndexItem>(
                    "SELECT * FROM ToolsIndexItem WHERE Kind = ? ORDER BY ModifiedTime DESC LIMIT " + MaxItems,
                    "File");
                foreach (var row in rows)
                {
                    if (row == null || string.IsNullOrWhiteSpace(row.FullPath))
                    {
                        continue;
                    }
                    var directory = row.IsDirectory;
                    var item = new LauncherItem
                    {
                        Title = row.FileName ?? System.IO.Path.GetFileName(row.FullPath),
                        Subtitle = row.FullPath,
                        Path = row.FullPath,
                        Kind = directory ? "文件夹" : "文件",
                        Extension = directory ? string.Empty : (row.Extension ?? string.Empty),
                        Size = row.Size,
                        Modified = row.ModifiedTime,
                        IsDirectory = directory,
                        Type = LauncherFileTypes.Classify(row.Extension, directory)
                    };

                    // 在后台预热中文标题的拼音，避免首次输入拼音时遍历全部索引。
                    if (!directory && item.Title.Any(Pinyin.IsHan))
                    {
                        _ = item.PinyinFull;
                        _ = item.PinyinInitials;
                    }

                    result.Add(item);
                }
            }
            return result;
        }
    }
}
