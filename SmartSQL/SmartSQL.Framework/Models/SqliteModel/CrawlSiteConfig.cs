using SQLite;
using System;
using System.Collections.Generic;

namespace SmartSqlTools.Framework.SqliteModel
{
    /// <summary>
    /// 采集站点配置表
    /// </summary>
    public class CrawlSiteConfig
    {
        /// <summary>
        /// 主键ID
        /// </summary>
        [PrimaryKey, AutoIncrement]
        public int SiteId { get; set; }

        /// <summary>
        /// 站点名称
        /// </summary>
        public string SiteName { get; set; }

        /// <summary>
        /// 站点分组（左侧分类切换用）
        /// </summary>
        public string Category { get; set; }

        /// <summary>
        /// 入口地址
        /// </summary>
        public string EntryUrl { get; set; }

        /// <summary>
        /// 列表项 XPath（相对文档）
        /// </summary>
        public string ListXPath { get; set; }

        /// <summary>
        /// 标题 XPath（相对列表项）
        /// </summary>
        public string TitleXPath { get; set; }

        /// <summary>
        /// 详情链接 XPath（相对列表项，取 @href）
        /// </summary>
        public string UrlXPath { get; set; }

        /// <summary>
        /// 摘要 XPath（相对列表项）
        /// </summary>
        public string SummaryXPath { get; set; }

        /// <summary>
        /// 作者 XPath（相对列表项）
        /// </summary>
        public string AuthorXPath { get; set; }

        /// <summary>
        /// 附加字段 XPath（相对列表项）
        /// </summary>
        public string ExtraXPath { get; set; }

        /// <summary>
        /// 附加字段名称，与 ExtraXPath 对应
        /// </summary>
        public string ExtraFieldName { get; set; }

        /// <summary>
        /// 每次采集条数上限
        /// </summary>
        public int MaxItems { get; set; }

        /// <summary>
        /// 采集目标表名后缀，实际表名为前缀 + 该值
        /// </summary>
        public string TableSuffix { get; set; }

        /// <summary>
        /// 是否启用
        /// </summary>
        public bool IsEnabled { get; set; }

        /// <summary>
        /// 创建时间
        /// </summary>
        public DateTime CreateTime { get; set; }

        [Ignore] public int FavoriteCount { get; set; }

        [Ignore] public int RecordCount { get; set; }
    }

    /// <summary>
    /// 采集结果表（含收藏标记）
    /// </summary>
    public class CrawlRecord
    {
        [PrimaryKey, AutoIncrement]
        public int RecordId { get; set; }

        /// <summary>
        /// 来源站点ID
        /// </summary>
        public int SiteId { get; set; }

        /// <summary>
        /// 来源站点名称
        /// </summary>
        public string SiteName { get; set; }

        /// <summary>
        /// 标题（清洗后）
        /// </summary>
        public string Title { get; set; }

        /// <summary>
        /// 详情地址（绝对地址）
        /// </summary>
        public string Url { get; set; }

        /// <summary>
        /// 摘要（清洗后）
        /// </summary>
        public string Summary { get; set; }

        /// <summary>
        /// 作者
        /// </summary>
        public string Author { get; set; }

        /// <summary>
        /// 附加字段名称
        /// </summary>
        public string ExtraFieldName { get; set; }

        /// <summary>
        /// 附加字段值
        /// </summary>
        public string ExtraValue { get; set; }

        /// <summary>
        /// 去重指纹（标题+地址）
        /// </summary>
        public string Fingerprint { get; set; }

        /// <summary>
        /// 是否收藏
        /// </summary>
        public bool IsFavorite { get; set; }

        /// <summary>
        /// 采集时间
        /// </summary>
        public DateTime CollectTime { get; set; }

        /// <summary>
        /// 是否已写入业务库
        /// </summary>
        public bool IsSynced { get; set; }

        [Ignore]
        public string SyncState => IsSynced ? "已写入" : "未写入";

        [Ignore]
        public string CollectTimeText => CollectTime.ToString("yyyy-MM-dd HH:mm");
    }
}
