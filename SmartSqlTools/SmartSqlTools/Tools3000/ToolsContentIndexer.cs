using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using SmartSqlTools.Framework;
using SmartSqlTools.Framework.SqliteModel;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 单篇正文文档。
    /// </summary>
    public sealed class ContentDoc
    {
        public string RootPath { get; set; }
        public string FullPath { get; set; }
        public string FileName { get; set; }
        public string Body { get; set; }
    }

    /// <summary>
    /// FTS5 检索命中。
    /// </summary>
    public sealed class ContentHit
    {
        public string FullPath { get; set; }
        public string FileName { get; set; }
        public string Snippet { get; set; }
    }

    /// <summary>
    /// 基于 SQLite FTS5（trigram）的正文索引：只提取文本类文件与 docx。
    /// 业务库不参与，索引写入 SmartSQL 本地库。
    /// </summary>
    public static class ToolsContentIndexer
    {
        private const string FtsTable = "ToolsFts";
        private const int MaxBodyChars = 60000;

        private static readonly HashSet<string> TextExtensions = new HashSet<string>(
            new[]
            {
                ".txt", ".md", ".markdown", ".log", ".csv", ".tsv", ".json", ".xml", ".html", ".htm",
                ".css", ".js", ".ts", ".jsx", ".tsx", ".cs", ".java", ".py", ".go", ".php", ".rb",
                ".sql", ".ini", ".config", ".yml", ".yaml", ".bat", ".cmd", ".ps1", ".sh",
                ".csproj", ".sln", ".props", ".targets", ".gradle", ".vue", ".xaml", ".resx"
            },
            StringComparer.OrdinalIgnoreCase);

        public static bool IsSupported(string path)
        {
            var ext = Path.GetExtension(path);
            return string.Equals(ext, ".docx", StringComparison.OrdinalIgnoreCase) ||
                   TextExtensions.Contains(ext ?? string.Empty);
        }

        /// <summary>
        /// 提供给预览窗口的纯文本读取（不写索引）。
        /// </summary>
        public static string ReadPreviewText(string path, int maxKb = 256)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return string.Empty;
            }
            var limit = Math.Max(16, maxKb) * 1024;
            if (string.Equals(Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase))
            {
                return ReadDocx(path, limit);
            }
            return ReadText(path, limit);
        }

        /// <summary>
        /// 建表；trigram 不可用时回落到 unicode61。
        /// </summary>
        public static void EnsureSchema(SQLiteHelper helper)
        {
            if (helper == null)
            {
                return;
            }
            try
            {
                helper.Execute(
                    "CREATE VIRTUAL TABLE IF NOT EXISTS ToolsFts USING fts5(RootPath UNINDEXED, FullPath UNINDEXED, FileName UNINDEXED, Body, tokenize='trigram')");
            }
            catch
            {
                try
                {
                    helper.Execute(
                        "CREATE VIRTUAL TABLE IF NOT EXISTS ToolsFts USING fts5(RootPath UNINDEXED, FullPath UNINDEXED, FileName UNINDEXED, Body)");
                }
                catch
                {
                    // 极端情况下不支持 FTS5：正文索引不可用，不影响文件索引
                }
            }
        }

        /// <summary>
        /// 从文件索引结果中提取正文。返回的文档数量受 maxFiles 限制。
        /// </summary>
        public static List<ContentDoc> Extract(IEnumerable<ToolsIndexItem> items, string rootPath,
            int maxFiles, int maxKb, Action<string> progress, CancellationToken token)
        {
            var docs = new List<ContentDoc>();
            if (items == null)
            {
                return docs;
            }
            var limit = Math.Max(1, maxFiles);
            var sizeLimit = Math.Max(16, maxKb) * 1024;
            var candidates = items
                .Where(x => x != null && IsSupported(x.FullPath))
                .ToList();

            var index = 0;
            foreach (var item in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (docs.Count >= limit)
                {
                    break;
                }
                index++;
                if (index % 50 == 0)
                {
                    progress?.Invoke($"正在提取正文 {index}/{candidates.Count}（已提取 {docs.Count} 篇）...");
                }

                try
                {
                    var info = new FileInfo(item.FullPath);
                    if (!info.Exists || info.Length <= 0 || info.Length > sizeLimit)
                    {
                        continue;
                    }
                    var body = ReadBody(item.FullPath, sizeLimit);
                    if (string.IsNullOrWhiteSpace(body))
                    {
                        continue;
                    }
                    if (body.Length > MaxBodyChars)
                    {
                        body = body.Substring(0, MaxBodyChars);
                    }
                    docs.Add(new ContentDoc
                    {
                        RootPath = rootPath,
                        FullPath = item.FullPath,
                        FileName = item.FileName,
                        Body = body
                    });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // 单文件读取失败不影响整体索引
                }
            }
            return docs;
        }

        /// <summary>
        /// 用当前根目录的正文重建 FTS 数据（先删后插，单事务）。
        /// </summary>
        public static int ReplaceRoot(SQLiteHelper helper, string rootPath, List<ContentDoc> docs,
            Action<string> progress, CancellationToken token)
        {
            if (helper == null)
            {
                return 0;
            }
            EnsureSchema(helper);
            if (docs == null || docs.Count == 0)
            {
                helper.Execute("DELETE FROM ToolsFts WHERE RootPath = ?", rootPath ?? string.Empty);
                return 0;
            }

            var inserted = 0;
            helper.db.RunInTransaction(() =>
            {
                helper.Execute("DELETE FROM ToolsFts WHERE RootPath = ?", rootPath ?? string.Empty);
                foreach (var doc in docs)
                {
                    token.ThrowIfCancellationRequested();
                    helper.Execute(
                        "INSERT INTO ToolsFts(RootPath, FullPath, FileName, Body) VALUES(?, ?, ?, ?)",
                        doc.RootPath ?? string.Empty,
                        doc.FullPath ?? string.Empty,
                        doc.FileName ?? string.Empty,
                        doc.Body ?? string.Empty);
                    inserted++;
                    if (inserted % 200 == 0)
                    {
                        progress?.Invoke($"正在写入正文索引 {inserted}/{docs.Count} ...");
                    }
                }
            });
            return inserted;
        }

        /// <summary>
        /// 全文检索。关键词至少 3 个字符（trigram 限制）；返回空表示无命中或索引不可用。
        /// </summary>
        public static List<ContentHit> Search(SQLiteHelper helper, string keyword, int limit)
        {
            var hits = new List<ContentHit>();
            if (helper == null || string.IsNullOrWhiteSpace(keyword))
            {
                return hits;
            }
            keyword = keyword.Trim();
            if (keyword.Length < 3)
            {
                return hits;
            }
            try
            {
                var expression = "\"" + keyword.Replace("\"", "\"\"") + "\"";
                return helper.db.Query<ContentHit>(
                    "SELECT FullPath, FileName, snippet(ToolsFts, 3, '[', ']', '…', 20) AS Snippet " +
                    "FROM ToolsFts WHERE ToolsFts MATCH ? ORDER BY rank LIMIT ?",
                    expression, Math.Max(1, limit));
            }
            catch
            {
                return hits;
            }
        }

        public static int Count(SQLiteHelper helper)
        {
            try
            {
                var rows = helper?.db.Query<FtsCount>("SELECT COUNT(*) AS C FROM ToolsFts");
                return rows == null || rows.Count == 0 ? 0 : rows[0].C;
            }
            catch
            {
                return 0;
            }
        }

        private sealed class FtsCount
        {
            public int C { get; set; }
        }

        private static string ReadBody(string path, int sizeLimit)
        {
            if (string.Equals(Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase))
            {
                return ReadDocx(path, sizeLimit);
            }
            return ReadText(path, sizeLimit);
        }

        private static string ReadText(string path, int sizeLimit)
        {
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var length = (int)Math.Min(stream.Length, sizeLimit);
                bytes = new byte[length];
                var read = 0;
                while (read < length)
                {
                    var n = stream.Read(bytes, read, length - read);
                    if (n <= 0)
                    {
                        break;
                    }
                    read += n;
                }
                if (read < length)
                {
                    Array.Resize(ref bytes, read);
                }
            }

            if (LooksBinary(bytes))
            {
                return string.Empty;
            }
            return DecodeText(bytes);
        }

        private static string DecodeText(byte[] bytes)
        {
            if (bytes.Length == 0)
            {
                return string.Empty;
            }
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            }

            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch
            {
                try
                {
                    return Encoding.GetEncoding(54936).GetString(bytes); // GB18030
                }
                catch
                {
                    return Encoding.Default.GetString(bytes);
                }
            }
        }

        private static bool LooksBinary(byte[] bytes)
        {
            if (bytes.Length == 0)
            {
                return false;
            }
            var sample = Math.Min(bytes.Length, 4096);
            var zero = 0;
            for (var i = 0; i < sample; i++)
            {
                if (bytes[i] == 0)
                {
                    zero++;
                }
            }
            return zero > sample / 100; // 超过 1% 的 NUL 视为二进制
        }

        private static string ReadDocx(string path, int sizeLimit)
        {
            using (var archive = ZipFile.OpenRead(path))
            {
                var entry = archive.GetEntry("word/document.xml");
                if (entry == null)
                {
                    return string.Empty;
                }
                using (var stream = entry.Open())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    var xml = reader.ReadToEnd();
                    if (xml.Length > sizeLimit * 4)
                    {
                        xml = xml.Substring(0, sizeLimit * 4);
                    }
                    XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                    var doc = XDocument.Parse(xml);
                    var builder = new StringBuilder();
                    foreach (var paragraph in doc.Descendants(w + "p"))
                    {
                        var text = string.Concat(paragraph.Descendants(w + "t").Select(x => x.Value));
                        if (text.Length > 0)
                        {
                            builder.AppendLine(text);
                        }
                        if (builder.Length > MaxBodyChars)
                        {
                            break;
                        }
                    }
                    return builder.ToString();
                }
            }
        }
    }
}
