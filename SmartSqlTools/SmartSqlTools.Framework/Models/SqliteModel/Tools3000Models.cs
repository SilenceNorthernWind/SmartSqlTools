using System;
using SQLite;

namespace SmartSqlTools.Framework.SqliteModel
{
    /// <summary>
    /// 剪贴板历史（本地库，仅本机使用）
    /// </summary>
    public class ClipboardItem
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }

        /// <summary>
        /// 类型：Text / Files / Image
        /// </summary>
        public string ContentType { get; set; }

        /// <summary>
        /// 文本内容、文件路径列表（换行分隔）或图片文件路径
        /// </summary>
        public string Content { get; set; }

        /// <summary>
        /// 列表展示用摘要
        /// </summary>
        public string Preview { get; set; }

        /// <summary>
        /// 内容指纹，用于去重
        /// </summary>
        public string Hash { get; set; }

        public bool IsFavorite { get; set; }

        /// <summary>
        /// 标签，逗号分隔
        /// </summary>
        public string Tags { get; set; }

        /// <summary>
        /// 备注
        /// </summary>
        public string Remark { get; set; }

        public DateTime CreateTime { get; set; }

        [Ignore]
        public string CreateTimeText => CreateTime.ToString("MM-dd HH:mm:ss");

        [Ignore]
        public string TypeText
        {
            get
            {
                switch (ContentType)
                {
                    case "Image": return "图片";
                    case "Files": return "文件";
                    default: return "文本";
                }
            }
        }
    }

    /// <summary>
    /// 文件 / 截图索引（本地库）
    /// </summary>
    public class ToolsIndexItem
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }

        /// <summary>
        /// 索引类型：File / Screenshot
        /// </summary>
        public string Kind { get; set; }

        /// <summary>
        /// 索引根目录
        /// </summary>
        public string RootPath { get; set; }

        public string FullPath { get; set; }

        public string FileName { get; set; }

        public string Extension { get; set; }

        /// <summary>
        /// 是否为目录。Everything 式搜索需要能直接打开/定位文件夹。
        /// </summary>
        public bool IsDirectory { get; set; }

        public long Size { get; set; }

        public DateTime ModifiedTime { get; set; }

        public bool IsFavorite { get; set; }

        /// <summary>
        /// 标签，逗号分隔
        /// </summary>
        public string Tags { get; set; }

        /// <summary>
        /// 备注
        /// </summary>
        public string Remark { get; set; }

        public DateTime CreateTime { get; set; }

        [Ignore]
        public string SizeText
        {
            get
            {
                if (Size <= 0) return "-";
                string[] units = { "B", "KB", "MB", "GB", "TB" };
                var value = (double)Size;
                var index = 0;
                while (value >= 1024 && index < units.Length - 1)
                {
                    value /= 1024;
                    index++;
                }
                return index == 0 ? $"{Size} B" : $"{value:0.##} {units[index]}";
            }
        }

        [Ignore]
        public string ModifiedText => ModifiedTime == default(DateTime) ? "-" : ModifiedTime.ToString("yyyy-MM-dd HH:mm");

        [Ignore]
        public string KindText => IsDirectory ? "文件夹" : (Kind == "Screenshot" ? "截图" : "文件");
    }
}
