using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using SmartSqlTools.Framework;
using SmartSqlTools.Framework.SqliteModel;

namespace SmartSqlTools.Tools3000.Search
{
    /// <summary>
    /// 启动器结果行。文件和动作共用同一个模型，UI 直接绑定。
    /// </summary>
    public sealed class LauncherItem
    {
        private string _initials;
        private string _pinyin;
        private string _nameLower;
        private string _pathLower;

        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string ActionKey { get; set; } = string.Empty;
        public string Arguments { get; set; } = string.Empty;
        public string Extension { get; set; } = string.Empty;
        public long Size { get; set; }
        public DateTime Modified { get; set; }
        public bool IsDirectory { get; set; }
        public LauncherTypeFilter Type { get; set; } = LauncherTypeFilter.Other;
        public int Score { get; set; }
        public bool IsContentHit { get; set; }
        public string Highlight { get; set; } = string.Empty;

        public string NameLower
        {
            get { return _nameLower ?? (_nameLower = (Title ?? string.Empty).ToLowerInvariant()); }
        }

        public string PathLower
        {
            get { return _pathLower ?? (_pathLower = (Subtitle ?? string.Empty).ToLowerInvariant()); }
        }

        public string PinyinFull
        {
            get { return _pinyin ?? (_pinyin = Pinyin.ToFullPinyin(Title)); }
        }

        public string PinyinInitials
        {
            get { return _initials ?? (_initials = Pinyin.ToInitials(Title)); }
        }

        public string ModifiedText
        {
            get
            {
                if (Modified == default(DateTime))
                {
                    return string.Empty;
                }
                var now = DateTime.Now;
                var today = now.Date;
                var day = Modified.Date;
                if (day == today)
                {
                    return "今天 " + Modified.ToString("HH:mm");
                }
                if (day == today.AddDays(-1))
                {
                    return "昨天 " + Modified.ToString("HH:mm");
                }
                if (day > today.AddDays(-7))
                {
                    var names = new[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
                    return names[(int)day.DayOfWeek] + " " + Modified.ToString("HH:mm");
                }
                if (day.Year == today.Year)
                {
                    return Modified.ToString("M月d日");
                }
                return Modified.ToString("yyyy年M月d日");
            }
        }

        public string SizeText
        {
            get
            {
                if (IsDirectory || Size <= 0)
                {
                    return string.Empty;
                }
                var value = (double)Size;
                var units = new[] { "B", "KB", "MB", "GB", "TB" };
                var index = 0;
                while (value >= 1024 && index < units.Length - 1)
                {
                    value /= 1024;
                    index++;
                }
                return (index == 0 ? value.ToString("0") : value.ToString("0.#")) + " " + units[index];
            }
        }

        public string IconGlyph
        {
            get { return LauncherFileTypes.Glyph(Type); }
        }

        public Brush IconBrush
        {
            get { return LauncherPalette.TypeBrush(Type); }
        }

        /// <summary>
        /// 返回标题里应该高亮的原文片段。直接命中返回原词；拼音/首字母命中时映射回汉字。
        /// </summary>
        public string GetHighlightText(string query)
        {
            query = (query ?? string.Empty).Trim();
            if (query.Length == 0 || string.IsNullOrEmpty(Title))
            {
                return string.Empty;
            }

            var direct = Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
            if (direct >= 0)
            {
                return Title.Substring(direct, query.Length);
            }
            if (query.Any(c => c >= 128))
            {
                return string.Empty;
            }

            var lower = query.ToLowerInvariant();

            // 全拼：把逐字读音拼起来，命中后映射回原字符区间
            var syllables = new List<string>();
            var starts = new List<int>();
            var ends = new List<int>();
            for (var i = 0; i < Title.Length; i++)
            {
                var c = Title[i];
                string syllable = null;
                if (Pinyin.IsHan(c))
                {
                    syllable = Pinyin.PrimarySyllable(c);
                }
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                {
                    syllable = char.ToLowerInvariant(c).ToString();
                }
                if (string.IsNullOrEmpty(syllable))
                {
                    continue;
                }
                syllables.Add(syllable);
                starts.Add(i);
                ends.Add(i + 1);
            }

            var joined = string.Concat(syllables);
            var index = joined.IndexOf(lower, StringComparison.Ordinal);
            if (index >= 0)
            {
                var start = -1;
                var end = -1;
                var position = 0;
                for (var i = 0; i < syllables.Count; i++)
                {
                    if (index < position + syllables[i].Length)
                    {
                        start = starts[i];
                        break;
                    }
                    position += syllables[i].Length;
                }
                var target = index + lower.Length;
                position = 0;
                for (var i = 0; i < syllables.Count; i++)
                {
                    if (target <= position + syllables[i].Length)
                    {
                        end = ends[i];
                        break;
                    }
                    position += syllables[i].Length;
                }
                if (start >= 0 && end > start)
                {
                    return Title.Substring(start, end - start);
                }
            }

            // 首字母：Visual Studio Code -> vsc；年度报告 -> ndbg
            var initials = new StringBuilder();
            var charIndexes = new List<int>();
            var inLatinWord = false;
            for (var i = 0; i < Title.Length; i++)
            {
                var c = Title[i];
                if (Pinyin.IsHan(c))
                {
                    inLatinWord = false;
                    var initial = Pinyin.PrimaryInitial(c);
                    if (initial.Length > 0)
                    {
                        initials.Append(initial);
                        charIndexes.Add(i);
                    }
                }
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                {
                    if (!inLatinWord)
                    {
                        initials.Append(char.ToLowerInvariant(c));
                        charIndexes.Add(i);
                    }
                    inLatinWord = true;
                }
                else if (c >= '0' && c <= '9')
                {
                    inLatinWord = false;
                    initials.Append(c);
                    charIndexes.Add(i);
                }
                else
                {
                    inLatinWord = false;
                }
            }

            var initialIndex = initials.ToString().IndexOf(lower, StringComparison.Ordinal);
            if (initialIndex >= 0 && initialIndex + lower.Length <= charIndexes.Count)
            {
                var start = charIndexes[initialIndex];
                var end = charIndexes[initialIndex + lower.Length - 1] + 1;
                return Title.Substring(start, end - start);
            }
            return string.Empty;
        }

        public override string ToString()
        {
            return Title + "  " + Subtitle;
        }
    }

    public static class LauncherPalette
    {
        private static readonly Dictionary<LauncherTypeFilter, Brush> Brushes =
            new Dictionary<LauncherTypeFilter, Brush>();

        public static Brush TypeBrush(LauncherTypeFilter type)
        {
            lock (Brushes)
            {
                if (Brushes.TryGetValue(type, out var brush))
                {
                    return brush;
                }
                string color;
                switch (type)
                {
                    case LauncherTypeFilter.Folder: color = "#E9A825"; break;
                    case LauncherTypeFilter.Document: color = "#2B7CD3"; break;
                    case LauncherTypeFilter.Image: color = "#23A26D"; break;
                    case LauncherTypeFilter.Video: color = "#8B5CF6"; break;
                    case LauncherTypeFilter.Audio: color = "#E1567C"; break;
                    case LauncherTypeFilter.Archive: color = "#C47B2A"; break;
                    case LauncherTypeFilter.Program: color = "#3A8DDE"; break;
                    case LauncherTypeFilter.Code: color = "#0F9BA8"; break;
                    default: color = "#7A8794"; break;
                }
                brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
                brush.Freeze();
                Brushes[type] = brush;
                return brush;
            }
        }
    }

    /// <summary>
    /// 启动器搜索：文件、应用、系统设置、动作、正文命中统一打分排序。
    /// </summary>
    public sealed class LauncherSearchEngine
    {
        private readonly SQLiteHelper _helper;
        private readonly List<LauncherItem> _files = new List<LauncherItem>();
        private readonly List<LauncherItem> _apps = new List<LauncherItem>();
        private readonly List<LauncherItem> _settings = new List<LauncherItem>();
        private readonly List<LauncherItem> _actions = new List<LauncherItem>();
        private readonly bool _contentEnabled;

        public LauncherSearchEngine(SQLiteHelper helper, IEnumerable<LauncherItem> actions, bool contentEnabled)
        {
            _helper = helper;
            _contentEnabled = contentEnabled;
            if (actions != null)
            {
                _actions.AddRange(actions);
            }
            _settings.AddRange(WindowsSettingsCatalog.Create());
        }

        public void LoadFiles(IEnumerable<ToolsIndexItem> items)
        {
            _files.Clear();
            if (items == null)
            {
                return;
            }
            foreach (var item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.FullPath))
                {
                    continue;
                }
                var directory = item.IsDirectory;
                _files.Add(new LauncherItem
                {
                    Title = item.FileName ?? Path.GetFileName(item.FullPath),
                    Subtitle = item.FullPath,
                    Path = item.FullPath,
                    Kind = directory ? "文件夹" : "文件",
                    Extension = directory ? string.Empty : (item.Extension ?? string.Empty),
                    Size = item.Size,
                    Modified = item.ModifiedTime,
                    IsDirectory = directory,
                    Type = LauncherFileTypes.Classify(item.Extension, directory)
                });
            }
        }

        /// <summary>
        /// 直接装载已构造好的结果行（共享缓存/探针注入）。
        /// </summary>
        public void LoadLauncherItems(IEnumerable<LauncherItem> items)
        {
            _files.Clear();
            if (items != null)
            {
                _files.AddRange(items);
            }
        }

        public void SetApps(IEnumerable<LauncherItem> apps)
        {
            _apps.Clear();
            if (apps != null)
            {
                _apps.AddRange(apps);
            }
        }

        public int FileCount => _files.Count;
        public int AppCount => _apps.Count;

        public List<LauncherItem> Search(string raw, LauncherScope scope, LauncherTypeFilter typeFilter,
            LauncherSort sort, int limit)
        {
            var query = ParsedQuery.Parse(raw);
            var keyword = (raw ?? string.Empty).Trim();
            var results = new List<LauncherItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 空查询：常用动作 + 最近文件/应用
            if (query.IsEmpty)
            {
                AddRange(results, seen, _actions, 0);
                if (scope == LauncherScope.All || scope == LauncherScope.Files)
                {
                    AddRange(results, seen, _files.OrderByDescending(x => x.Modified).Take(18), 0);
                }
                if (scope == LauncherScope.All || scope == LauncherScope.Apps)
                {
                    AddRange(results, seen, _apps.Take(12), 0);
                }
                if (scope == LauncherScope.Settings)
                {
                    AddRange(results, seen, _settings, 0);
                }
                return Sort(results, sort).Take(limit).ToList();
            }

            IEnumerable<LauncherItem> candidates;
            switch (scope)
            {
                case LauncherScope.Files:
                    candidates = _files;
                    break;
                case LauncherScope.Content:
                    candidates = Enumerable.Empty<LauncherItem>();
                    break;
                case LauncherScope.Apps:
                    candidates = _apps;
                    break;
                case LauncherScope.Settings:
                    candidates = _settings;
                    break;
                case LauncherScope.Actions:
                    candidates = _actions;
                    break;
                default:
                    candidates = _files.Concat(_apps).Concat(_settings).Concat(_actions);
                    break;
            }

            // 直接路径/网址
            if (keyword.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                keyword.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new LauncherItem
                {
                    Title = "打开网址",
                    Subtitle = keyword,
                    Path = keyword,
                    Kind = "网址",
                    Type = LauncherTypeFilter.Program,
                    Score = 5000
                });
            }
            else if (File.Exists(keyword))
            {
                var file = new FileInfo(keyword);
                var item = FromPath(file.FullName, false);
                item.Title = "打开文件：" + item.Title;
                item.Score = 5000;
                results.Add(item);
            }
            else if (Directory.Exists(keyword))
            {
                var item = FromPath(keyword, true);
                item.Title = "打开文件夹：" + item.Title;
                item.Score = 5000;
                results.Add(item);
            }

            if (scope != LauncherScope.Content)
            {
                foreach (var item in candidates)
                {
                    if (!MatchesFilters(item, query, keyword))
                    {
                        continue;
                    }
                    var score = ScoreItem(item, query, keyword);
                    if (score <= 0)
                    {
                        continue;
                    }
                    if (typeFilter != LauncherTypeFilter.All && item.Type != typeFilter &&
                        string.IsNullOrEmpty(item.ActionKey))
                    {
                        continue;
                    }
                    item.Score = score;
                    results.Add(item);
                }
            }

            // 正文命中（文件范围/全部时作为补充）
            var resultPaths = new HashSet<string>(results.Select(x => x.Path ?? string.Empty), StringComparer.OrdinalIgnoreCase);
            if (_contentEnabled && keyword.Length >= 2 && (scope == LauncherScope.All || scope == LauncherScope.Content))
            {
                try
                {
                    foreach (var hit in ToolsContentIndexer.Search(_helper, keyword, scope == LauncherScope.Content ? 100 : 8))
                    {
                        if (!seen.Add(hit.FullPath) || !resultPaths.Add(hit.FullPath))
                        {
                            continue;
                        }
                        var snippet = (hit.Snippet ?? string.Empty).Replace("[", string.Empty).Replace("]", string.Empty).Trim();
                        var extension = Path.GetExtension(hit.FullPath) ?? string.Empty;
                        results.Add(new LauncherItem
                        {
                            Title = hit.FileName,
                            Subtitle = "正文命中：" + snippet,
                            Path = hit.FullPath,
                            Kind = "正文",
                            Extension = extension,
                            Type = LauncherFileTypes.Classify(extension, false),
                            IsContentHit = true,
                            Score = scope == LauncherScope.Content ? 2000 : 380
                        });
                    }
                }
                catch
                {
                    // 正文索引不可用时忽略
                }
            }

            if (typeFilter != LauncherTypeFilter.All && scope == LauncherScope.Content)
            {
                results = results.Where(x => x.Type == typeFilter).ToList();
            }

            return Sort(results, sort).Take(limit).ToList();
        }

        private static IEnumerable<LauncherItem> Sort(List<LauncherItem> items, LauncherSort sort)
        {
            switch (sort)
            {
                case LauncherSort.Newest:
                    return items.OrderByDescending(x => x.Modified).ThenByDescending(x => x.Score);
                case LauncherSort.Oldest:
                    return items.OrderBy(x => x.Modified == default(DateTime) ? DateTime.MaxValue : x.Modified)
                        .ThenByDescending(x => x.Score);
                default:
                    return items.OrderByDescending(x => x.Score)
                        .ThenByDescending(x => x.Modified);
            }
        }

        private static void AddRange(List<LauncherItem> target, HashSet<string> seen, IEnumerable<LauncherItem> items, int score)
        {
            foreach (var item in items)
            {
                var key = item.Path ?? item.ActionKey ?? item.Title;
                if (!seen.Add(key))
                {
                    continue;
                }
                item.Score = score;
                target.Add(item);
            }
        }

        private LauncherItem FromPath(string path, bool directory)
        {
            var info = directory ? null : new FileInfo(path);
            var extension = directory ? string.Empty : Path.GetExtension(path);
            return new LauncherItem
            {
                Title = directory
                    ? new DirectoryInfo(path).Name
                    : Path.GetFileName(path),
                Subtitle = path,
                Path = path,
                Kind = directory ? "文件夹" : "文件",
                Extension = extension,
                Size = info?.Length ?? 0,
                Modified = directory ? Directory.GetLastWriteTime(path) : info.LastWriteTime,
                IsDirectory = directory,
                Type = LauncherFileTypes.Classify(extension, directory)
            };
        }

        private static bool MatchesFilters(LauncherItem item, ParsedQuery query, string keyword)
        {
            foreach (var token in query.Groups.SelectMany(g => g))
            {
                if (token.Extensions.Count > 0)
                {
                    var ext = item.Extension ?? Path.GetExtension(item.Path ?? string.Empty);
                    if (!token.Extensions.Any(x => string.Equals(x, ext, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }
                }
                if (token.Type.HasValue && item.Type != token.Type.Value)
                {
                    return false;
                }
                if (token.SizeMin.HasValue || token.SizeMax.HasValue)
                {
                    if (item.IsDirectory)
                    {
                        return false;
                    }
                    if (token.SizeMin.HasValue && item.Size < token.SizeMin.Value)
                    {
                        return false;
                    }
                    if (token.SizeMax.HasValue && item.Size > token.SizeMax.Value)
                    {
                        return false;
                    }
                }
                if (token.AgeMinDays.HasValue || token.AgeMaxDays.HasValue)
                {
                    if (item.Modified == default(DateTime))
                    {
                        return false;
                    }
                    var days = (DateTime.Now - item.Modified).TotalDays;
                    if (token.AgeMaxDays.HasValue && days > token.AgeMaxDays.Value)
                    {
                        return false;
                    }
                    if (token.AgeMinDays.HasValue && days < token.AgeMinDays.Value)
                    {
                        return false;
                    }
                }
            }

            // 排除条件：任一命中则丢弃
            foreach (var token in query.Groups.SelectMany(g => g).Where(t => t.Exclude && t.HasText))
            {
                if (ScoreText(item, token, keyword, true) > 0)
                {
                    return false;
                }
            }
            return true;
        }

        private static int ScoreItem(LauncherItem item, ParsedQuery query, string keyword)
        {
            var best = 0;
            foreach (var group in query.Groups)
            {
                var total = 0;
                var ok = true;
                var hasText = false;
                foreach (var token in group)
                {
                    if (token.Exclude)
                    {
                        continue;
                    }
                    if (!token.HasText)
                    {
                        continue;
                    }
                    hasText = true;
                    var score = ScoreText(item, token, keyword, false);
                    if (score <= 0)
                    {
                        ok = false;
                        break;
                    }
                    total += score;
                }
                if (ok)
                {
                    // 只有 ext:/size:/dm: 这类过滤条件时，所有命中的条目同分
                    if (!hasText)
                    {
                        total = 1;
                    }
                    if (total > best)
                    {
                        best = total;
                    }
                }
            }
            return best;
        }

        private static int ScoreText(LauncherItem item, QueryToken token, string keyword, bool excludeOnly)
        {
            var text = token.Text;
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }
            var name = item.NameLower;
            var path = item.PathLower;

            if (name.Length == 0)
            {
                name = (item.Title ?? string.Empty).ToLowerInvariant();
            }

            if (name == text) return 1200;
            if (name.StartsWith(text, StringComparison.Ordinal)) return 1000;
            var index = name.IndexOf(text, StringComparison.Ordinal);
            if (index >= 0) return 820 - Math.Min(index * 3, 180);

            // 文件名里没有时再试全拼/首字母，避免把路径命中排得太高
            if (!token.Phrase && IsAscii(text))
            {
                var pinyin = item.PinyinFull;
                if (pinyin.Length > 0)
                {
                    if (pinyin == text) return 760;
                    if (pinyin.StartsWith(text, StringComparison.Ordinal)) return 700;
                    if (pinyin.IndexOf(text, StringComparison.Ordinal) >= 0) return 600;
                }
                var initials = item.PinyinInitials;
                if (initials.Length > 0)
                {
                    if (initials == text) return 740;
                    if (initials.StartsWith(text, StringComparison.Ordinal)) return 680;
                    if (initials.IndexOf(text, StringComparison.Ordinal) >= 0) return 560;
                }
            }

            if (path.IndexOf(text, StringComparison.Ordinal) >= 0)
            {
                return excludeOnly ? 1 : 260;
            }

            // 空格分隔的多词查询：按词逐个匹配
            if (!token.Phrase && text.IndexOf(' ') > 0)
            {
                var parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0 && parts.All(p => name.IndexOf(p, StringComparison.Ordinal) >= 0))
                {
                    return 500;
                }
            }
            return 0;
        }

        private static bool IsAscii(string text)
        {
            return text.All(c => c < 128);
        }
    }
}
