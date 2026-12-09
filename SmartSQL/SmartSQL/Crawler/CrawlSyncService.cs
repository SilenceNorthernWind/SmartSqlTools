using System;
using System.Collections.Generic;
using System.Linq;
using SqlSugar;
using SmartSqlTools.Framework;
using SmartSqlTools.Framework.SqliteModel;

namespace SmartSqlTools.Crawler
{
    /// <summary>
    /// 采集数据写入业务库时使用的实体（表名由站点配置决定）
    /// </summary>
    public class CrawlRecordEntity
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        [SugarColumn(Length = 200)]
        public string SiteName { get; set; }

        [SugarColumn(Length = 500)]
        public string Title { get; set; }

        [SugarColumn(Length = 1000)]
        public string Url { get; set; }

        [SugarColumn(Length = 2000, IsNullable = true)]
        public string Summary { get; set; }

        [SugarColumn(Length = 200)]
        public string Author { get; set; }

        [SugarColumn(Length = 200)]
        public string ExtraFieldName { get; set; }

        [SugarColumn(Length = 500)]
        public string ExtraValue { get; set; }

        public bool IsFavorite { get; set; }

        public DateTime CollectTime { get; set; }

        [SugarColumn(Length = 64)]
        public string Fingerprint { get; set; }
    }

    /// <summary>
    /// 采集结果同步到已连接业务数据库
    /// </summary>
    public static class CrawlSyncService
    {
        private const string DefaultTableName = "crawl_records";

        /// <summary>
        /// 计算目标表名
        /// </summary>
        public static string ResolveTableName(CrawlSiteConfig config)
        {
            if (config == null || string.IsNullOrWhiteSpace(config.TableSuffix))
            {
                return DefaultTableName;
            }
            var suffix = config.TableSuffix.Trim();
            var tableName = suffix.StartsWith("crawl_", StringComparison.OrdinalIgnoreCase)
                ? suffix
                : $"crawl_{suffix}";
            return SafeName(tableName);
        }

        /// <summary>
        /// 写入业务库，返回写入条数
        /// </summary>
        public static int Write(List<CrawlRecord> records, ConnectConfigs connect, string database, string tableName,
            out string error)
        {
            error = null;
            if (records == null || !records.Any())
            {
                error = "没有可写入的数据";
                return 0;
            }
            if (connect == null)
            {
                error = "请先选择数据库连接";
                return 0;
            }
            if (string.IsNullOrWhiteSpace(tableName))
            {
                tableName = DefaultTableName;
            }
            tableName = SafeName(tableName);

            try
            {
                var db = SugarFactory.GetInstance(connect.DbType, connect.SelectedDbConnectString(database));
                db.MappingTables.Add(nameof(CrawlRecordEntity), tableName);
                db.CodeFirst.InitTables(typeof(CrawlRecordEntity));

                var entities = records.Select(x => new CrawlRecordEntity
                {
                    SiteName = x.SiteName,
                    Title = x.Title,
                    Url = x.Url,
                    Summary = x.Summary,
                    Author = x.Author,
                    ExtraFieldName = x.ExtraFieldName,
                    ExtraValue = x.ExtraValue,
                    IsFavorite = x.IsFavorite,
                    CollectTime = x.CollectTime,
                    Fingerprint = x.Fingerprint
                }).ToList();

                return db.Insertable(entities).ExecuteCommand();
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return 0;
            }
        }

        /// <summary>
        /// 过滤掉可能破坏 SQL 的字符
        /// </summary>
        private static string SafeName(string name)
        {
            var chars = name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray();
            var result = new string(chars);
            if (string.IsNullOrEmpty(result))
            {
                return DefaultTableName;
            }
            if (char.IsDigit(result[0]))
            {
                result = "_" + result;
            }
            return result;
        }
    }
}
