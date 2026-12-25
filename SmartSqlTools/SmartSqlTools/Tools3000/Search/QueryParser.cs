using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SmartSqlTools.Tools3000.Search
{
    public enum LauncherScope
    {
        All,
        Files,
        Content,
        Apps,
        Settings,
        Actions
    }

    public enum LauncherTypeFilter
    {
        All,
        Folder,
        Document,
        Image,
        Video,
        Audio,
        Archive,
        Program,
        Code,
        Other
    }

    public enum LauncherSort
    {
        Relevance,
        Newest,
        Oldest
    }

    /// <summary>
    /// 查询里的一个条件。文本条件用 Text；ext / size / dm / type 用对应字段。
    /// </summary>
    public sealed class QueryToken
    {
        public string Text { get; set; } = string.Empty;
        public bool Exclude { get; set; }
        public bool Phrase { get; set; }
        public bool HasText => !string.IsNullOrEmpty(Text);
        public List<string> Extensions { get; } = new List<string>();
        public long? SizeMin { get; set; }
        public long? SizeMax { get; set; }
        public long? AgeMaxDays { get; set; }
        public long? AgeMinDays { get; set; }
        public LauncherTypeFilter? Type { get; set; }
    }

    /// <summary>
    /// 解析后的查询：若干个 OR 分组，每组内的条件是 AND 关系。
    /// 支持 "短语"、!排除、ext:pdf,docx、*.pdf、size:&gt;10mb、dm:7d、type:图片、| 或。
    /// </summary>
    public sealed class ParsedQuery
    {
        public List<List<QueryToken>> Groups { get; } = new List<List<QueryToken>>();

        public bool IsEmpty
        {
            get { return Groups.Count == 0 || Groups.All(g => g.Count == 0); }
        }

        public IEnumerable<QueryToken> TextTokens
        {
            get { return Groups.SelectMany(g => g).Where(t => t.HasText && !t.Exclude); }
        }

        public static ParsedQuery Parse(string raw)
        {
            var result = new ParsedQuery();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return result;
            }

            foreach (var part in SplitAlternatives(raw))
            {
                var group = new List<QueryToken>();
                foreach (var piece in SplitTerms(part))
                {
                    var token = ParseToken(piece);
                    if (token != null)
                    {
                        group.Add(token);
                    }
                }
                if (group.Count > 0)
                {
                    result.Groups.Add(group);
                }
            }
            return result;
        }

        private static IEnumerable<string> SplitAlternatives(string raw)
        {
            var builder = new StringBuilder();
            var quoted = false;
            foreach (var c in raw)
            {
                if (c == '"')
                {
                    quoted = !quoted;
                    builder.Append(c);
                }
                else if (!quoted && c == '|')
                {
                    if (builder.ToString().Trim().Length > 0)
                    {
                        yield return builder.ToString();
                    }
                    builder.Clear();
                }
                else
                {
                    builder.Append(c);
                }
            }
            if (builder.ToString().Trim().Length > 0)
            {
                yield return builder.ToString();
            }
        }

        private static IEnumerable<string> SplitTerms(string raw)
        {
            var builder = new StringBuilder();
            var quoted = false;
            foreach (var c in raw)
            {
                if (c == '"')
                {
                    quoted = !quoted;
                    builder.Append(c);
                }
                else if (!quoted && char.IsWhiteSpace(c))
                {
                    if (builder.Length > 0)
                    {
                        yield return builder.ToString();
                        builder.Clear();
                    }
                }
                else
                {
                    builder.Append(c);
                }
            }
            if (builder.Length > 0)
            {
                yield return builder.ToString();
            }
        }

        private static QueryToken ParseToken(string piece)
        {
            if (string.IsNullOrWhiteSpace(piece))
            {
                return null;
            }

            var token = new QueryToken();
            var text = piece.Trim();
            if (text.StartsWith("!", StringComparison.Ordinal) && text.Length > 1)
            {
                token.Exclude = true;
                text = text.Substring(1).Trim();
                if (text.Length == 0)
                {
                    return null;
                }
            }

            if (text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"')
            {
                token.Phrase = true;
                text = text.Substring(1, text.Length - 2).Trim();
                token.Text = text.ToLowerInvariant();
                return token.Text.Length == 0 ? null : token;
            }

            var lower = text.ToLowerInvariant();
            if (lower.StartsWith("ext:", StringComparison.Ordinal))
            {
                foreach (var ext in lower.Substring(4).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var normalized = ext.Trim().TrimStart('*').TrimStart('.');
                    if (normalized.Length > 0)
                    {
                        token.Extensions.Add("." + normalized);
                    }
                }
                return token.Extensions.Count == 0 ? null : token;
            }

            if (lower.StartsWith("*.", StringComparison.Ordinal) && lower.Length > 2)
            {
                token.Extensions.Add("." + lower.Substring(2).TrimStart('.'));
                return token;
            }

            if (lower.StartsWith("size:", StringComparison.Ordinal))
            {
                if (ParseRange(lower.Substring(5), ParseSize, out var min, out var max))
                {
                    token.SizeMin = min;
                    token.SizeMax = max;
                    return token;
                }
                return null;
            }

            if (lower.StartsWith("dm:", StringComparison.Ordinal) || lower.StartsWith("date:", StringComparison.Ordinal))
            {
                var value = lower.StartsWith("dm:", StringComparison.Ordinal) ? lower.Substring(3) : lower.Substring(5);
                if (ParseAgeRange(value, token))
                {
                    return token;
                }
                return null;
            }

            if (lower.StartsWith("type:", StringComparison.Ordinal))
            {
                var type = ParseType(lower.Substring(5));
                if (type.HasValue)
                {
                    token.Type = type;
                    return token;
                }
                return null;
            }

            token.Text = lower;
            return token;
        }

        private static bool ParseRange(string text, Func<string, long?> parser, out long? min, out long? max)
        {
            min = null;
            max = null;
            text = (text ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                return false;
            }

            var rangeIndex = text.IndexOf("..", StringComparison.Ordinal);
            if (rangeIndex < 0)
            {
                rangeIndex = text.IndexOf('-', 1);
            }
            if (rangeIndex > 0)
            {
                var left = parser(text.Substring(0, rangeIndex));
                var right = parser(text.Substring(rangeIndex + (text[rangeIndex] == '.' ? 2 : 1)));
                if (!left.HasValue || !right.HasValue)
                {
                    return false;
                }
                min = left;
                max = right;
                return true;
            }

            if (text[0] == '>')
            {
                var value = parser(text.Substring(1));
                if (!value.HasValue)
                {
                    return false;
                }
                min = value;
                return true;
            }
            if (text[0] == '<')
            {
                var value = parser(text.Substring(1));
                if (!value.HasValue)
                {
                    return false;
                }
                max = value;
                return true;
            }

            var exact = parser(text);
            if (!exact.HasValue)
            {
                return false;
            }
            min = exact;
            max = exact;
            return true;
        }

        private static long? ParseSize(string text)
        {
            text = (text ?? string.Empty).Trim().ToLowerInvariant();
            if (text.Length == 0)
            {
                return null;
            }
            long multiplier = 1;
            string number = text;
            var units = new[]
            {
                new { Suffix = "tb", Value = 1024L * 1024 * 1024 * 1024 },
                new { Suffix = "gb", Value = 1024L * 1024 * 1024 },
                new { Suffix = "mb", Value = 1024L * 1024 },
                new { Suffix = "kb", Value = 1024L },
                new { Suffix = "b", Value = 1L }
            };
            foreach (var unit in units)
            {
                if (text.EndsWith(unit.Suffix, StringComparison.Ordinal))
                {
                    multiplier = unit.Value;
                    number = text.Substring(0, text.Length - unit.Suffix.Length);
                    break;
                }
            }
            if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return (long)(value * multiplier);
            }
            return null;
        }

        private static bool ParseAgeRange(string text, QueryToken token)
        {
            text = (text ?? string.Empty).Trim().TrimEnd('d');
            if (text.Length == 0)
            {
                return false;
            }

            var rangeIndex = text.IndexOf("..", StringComparison.Ordinal);
            if (rangeIndex < 0)
            {
                rangeIndex = text.IndexOf('-', 1);
            }
            if (rangeIndex > 0)
            {
                var min = ParseDays(text.Substring(0, rangeIndex));
                var max = ParseDays(text.Substring(rangeIndex + (text[rangeIndex] == '.' ? 2 : 1)));
                if (!min.HasValue || !max.HasValue)
                {
                    return false;
                }
                token.AgeMinDays = min;
                token.AgeMaxDays = max;
                return true;
            }

            if (text[0] == '>')
            {
                var min = ParseDays(text.Substring(1));
                if (!min.HasValue) return false;
                token.AgeMinDays = min;
                return true;
            }
            if (text[0] == '<')
            {
                var max = ParseDays(text.Substring(1));
                if (!max.HasValue) return false;
                token.AgeMaxDays = max;
                return true;
            }

            // dm:7d 表示“最近 7 天”
            var days = ParseDays(text);
            if (!days.HasValue)
            {
                return false;
            }
            token.AgeMaxDays = days;
            return true;
        }

        private static long? ParseDays(string text)
        {
            text = (text ?? string.Empty).Trim().ToLowerInvariant().TrimEnd('d');
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return (long)value;
            }
            return null;
        }

        private static LauncherTypeFilter? ParseType(string text)
        {
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "folder":
                case "dir":
                case "文件夹":
                    return LauncherTypeFilter.Folder;
                case "document":
                case "doc":
                case "文档":
                    return LauncherTypeFilter.Document;
                case "image":
                case "pic":
                case "图片":
                    return LauncherTypeFilter.Image;
                case "video":
                case "视频":
                    return LauncherTypeFilter.Video;
                case "audio":
                case "music":
                case "音频":
                    return LauncherTypeFilter.Audio;
                case "archive":
                case "zip":
                case "压缩包":
                    return LauncherTypeFilter.Archive;
                case "program":
                case "app":
                case "exe":
                case "程序":
                    return LauncherTypeFilter.Program;
                case "code":
                case "代码":
                    return LauncherTypeFilter.Code;
                case "other":
                case "其他":
                    return LauncherTypeFilter.Other;
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// 扩展名到类型分类，供类型标签和 type: 语法共用。
    /// </summary>
    public static class LauncherFileTypes
    {
        private static readonly HashSet<string> Documents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".doc", ".docx", ".docm", ".dot", ".dotx", ".xls", ".xlsx", ".xlsm", ".xlsb", ".csv",
            ".ppt", ".pptx", ".pps", ".ppsx", ".pdf", ".txt", ".rtf", ".md", ".markdown", ".wps",
            ".et", ".dps", ".odt", ".ods", ".odp", ".epub", ".mobi", ".azw3", ".chm", ".log", ".ini"
        };

        private static readonly HashSet<string> Images = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".svg",
            ".heic", ".heif", ".raw", ".psd", ".ai"
        };

        private static readonly HashSet<string> Videos = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".ts", ".3gp"
        };

        private static readonly HashSet<string> Audio = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".ape", ".opus", ".mid", ".midi"
        };

        private static readonly HashSet<string> Archives = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".tgz", ".tbz2", ".cab", ".iso", ".zst", ".lz4"
        };

        private static readonly HashSet<string> Programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".lnk", ".msi", ".msc", ".bat", ".cmd", ".ps1", ".vbs", ".jar", ".appref-ms", ".url"
        };

        private static readonly HashSet<string> Code = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".vb", ".js", ".ts", ".jsx", ".tsx", ".py", ".java", ".c", ".h", ".cpp", ".hpp",
            ".go", ".rs", ".rb", ".php", ".html", ".htm", ".css", ".scss", ".less", ".json", ".xml",
            ".yml", ".yaml", ".sql", ".sh", ".psm1", ".csproj", ".sln", ".xaml", ".vue", ".swift", ".kt"
        };

        public static LauncherTypeFilter Classify(string extension, bool isDirectory)
        {
            if (isDirectory)
            {
                return LauncherTypeFilter.Folder;
            }
            if (Documents.Contains(extension)) return LauncherTypeFilter.Document;
            if (Images.Contains(extension)) return LauncherTypeFilter.Image;
            if (Videos.Contains(extension)) return LauncherTypeFilter.Video;
            if (Audio.Contains(extension)) return LauncherTypeFilter.Audio;
            if (Archives.Contains(extension)) return LauncherTypeFilter.Archive;
            if (Programs.Contains(extension)) return LauncherTypeFilter.Program;
            if (Code.Contains(extension)) return LauncherTypeFilter.Code;
            return LauncherTypeFilter.Other;
        }

        public static string DisplayName(LauncherTypeFilter type)
        {
            switch (type)
            {
                case LauncherTypeFilter.Folder: return "文件夹";
                case LauncherTypeFilter.Document: return "文档";
                case LauncherTypeFilter.Image: return "图片";
                case LauncherTypeFilter.Video: return "视频";
                case LauncherTypeFilter.Audio: return "音频";
                case LauncherTypeFilter.Archive: return "压缩包";
                case LauncherTypeFilter.Program: return "程序";
                case LauncherTypeFilter.Code: return "代码";
                case LauncherTypeFilter.Other: return "其他";
                default: return "不限";
            }
        }

        public static string Glyph(LauncherTypeFilter type)
        {
            switch (type)
            {
                case LauncherTypeFilter.Folder: return "\uE8B7";
                case LauncherTypeFilter.Document: return "\uE8A5";
                case LauncherTypeFilter.Image: return "\uEB9F";
                case LauncherTypeFilter.Video: return "\uE714";
                case LauncherTypeFilter.Audio: return "\uE8D6";
                case LauncherTypeFilter.Archive: return "\uE7B8";
                case LauncherTypeFilter.Program: return "\uE756";
                case LauncherTypeFilter.Code: return "\uE943";
                default: return "\uE7C3";
            }
        }
    }
}
