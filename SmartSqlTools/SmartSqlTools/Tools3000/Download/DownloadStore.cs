using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace SmartSqlTools.Tools3000.Download
{
    /// <summary>
    /// 下载任务轻量持久化：与 Tools3000Config.xml 放在同一目录，避免污染业务库。
    /// </summary>
    public static class DownloadStore
    {
        public static string StorePath
        {
            get
            {
                var dir = Path.GetDirectoryName(Tools3000ConfigService.ConfigPath);
                return Path.Combine(string.IsNullOrEmpty(dir) ? AppDomain.CurrentDomain.BaseDirectory : dir, "Downloads.xml");
            }
        }

        public static List<DownloadTask> Load()
        {
            var tasks = new List<DownloadTask>();
            try
            {
                if (!File.Exists(StorePath))
                {
                    return tasks;
                }
                var doc = XDocument.Load(StorePath);
                var root = doc.Root;
                if (root == null)
                {
                    return tasks;
                }
                foreach (var element in root.Elements("Task"))
                {
                    var task = new DownloadTask
                    {
                        Url = (string)element.Attribute("Url") ?? string.Empty,
                        FileName = (string)element.Attribute("FileName") ?? string.Empty,
                        SavePath = (string)element.Attribute("SavePath") ?? string.Empty
                    };
                    long total;
                    long received;
                    if (long.TryParse((string)element.Attribute("Total"), out total))
                    {
                        task.SetKnownSize(total, 0);
                    }
                    if (long.TryParse((string)element.Attribute("Received"), out received))
                    {
                        task.SetKnownSize(total, received);
                    }
                    task.Restore((string)element.Attribute("Status"));
                    if (!string.IsNullOrWhiteSpace(task.Url))
                    {
                        tasks.Add(task);
                    }
                }
            }
            catch
            {
                // 损坏时忽略历史记录
            }
            return tasks;
        }

        public static void Save(IEnumerable<DownloadTask> tasks)
        {
            try
            {
                var list = tasks == null ? new List<DownloadTask>() : tasks.ToList();
                var root = new XElement("Downloads",
                    list.Select(t => new XElement("Task",
                        new XAttribute("Url", t.Url ?? string.Empty),
                        new XAttribute("FileName", t.FileName ?? string.Empty),
                        new XAttribute("SavePath", t.SavePath ?? string.Empty),
                        new XAttribute("Status", t.Status ?? string.Empty),
                        new XAttribute("Total", t.Total),
                        new XAttribute("Received", t.Received))));
                var dir = Path.GetDirectoryName(StorePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                new XDocument(new XDeclaration("1.0", "utf-8", null), root).Save(StorePath);
            }
            catch
            {
            }
        }
    }
}
