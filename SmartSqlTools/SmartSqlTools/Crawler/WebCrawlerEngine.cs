using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DotnetSpider;
using DotnetSpider.DataFlow;
using DotnetSpider.DataFlow.Parser;
using DotnetSpider.Downloader;
using DotnetSpider.Http;
using DotnetSpider.Scheduler;
using DotnetSpider.Scheduler.Component;
using DotnetSpider.Selector;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartSqlTools.Framework.SqliteModel;

namespace SmartSqlTools.Crawler
{
    /// <summary>
    /// 爬虫运行期间共享的上下文（DotnetSpider 通过 DI 创建 Spider，无法直接注入自定义参数）
    /// </summary>
    internal static class CrawlContext
    {
        public static CrawlSiteConfig Config;
        public static List<CrawlRecord> Sink;
        public static int DuplicateCount;
        public static Action<string> Log = _ => { };
    }

    internal class CrawlSpider : Spider
    {
        public CrawlSpider(IOptions<SpiderOptions> options, DependenceServices services, ILogger<Spider> logger)
            : base(options, services, logger)
        {
        }

        protected override async Task InitializeAsync(CancellationToken stoppingToken = default)
        {
            AddDataFlow(new SiteDataParser());
            AddDataFlow(new ConsoleStorage());
            CrawlContext.Log($"请求入口页：{CrawlContext.Config.EntryUrl}");
            await AddRequestsAsync(new Request(CrawlContext.Config.EntryUrl) { Timeout = 20000 });
        }
    }

    internal class SiteDataParser : DataParser
    {
        private static readonly Regex BlankRegex = new Regex(@"\s+", RegexOptions.Compiled);

        public override Task InitializeAsync() => Task.CompletedTask;

        protected override Task ParseAsync(DataFlowContext context)
        {
            var config = CrawlContext.Config;
            var sink = CrawlContext.Sink;
            if (config == null || sink == null)
            {
                return Task.CompletedTask;
            }

            var listXPath = string.IsNullOrWhiteSpace(config.ListXPath) ? "//body" : config.ListXPath;
            var nodes = context.Selectable.SelectList(Selectors.XPath(listXPath));
            if (nodes == null || !nodes.Any())
            {
                CrawlContext.Log($"页面未匹配到列表节点：{listXPath}");
                return Task.CompletedTask;
            }

            var existing = new HashSet<string>(
                sink.Where(x => !string.IsNullOrEmpty(x.Fingerprint)).Select(x => x.Fingerprint));

            foreach (var node in nodes)
            {
                if (config.MaxItems > 0 && sink.Count >= config.MaxItems)
                {
                    break;
                }

                var title = Clean(Pick(node, config.TitleXPath));
                var url = Clean(Pick(node, config.UrlXPath));
                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }

                url = ToAbsoluteUrl(config.EntryUrl, url);
                var summary = Clean(Pick(node, config.SummaryXPath));
                var author = Clean(Pick(node, config.AuthorXPath));
                var extra = Clean(Pick(node, config.ExtraXPath));
                var fingerprint = Fingerprint(title, url);

                if (!existing.Add(fingerprint))
                {
                    CrawlContext.DuplicateCount++;
                    continue;
                }

                sink.Add(new CrawlRecord
                {
                    SiteId = config.SiteId,
                    SiteName = config.SiteName,
                    Title = title,
                    Url = url,
                    Summary = summary,
                    Author = author,
                    ExtraFieldName = config.ExtraFieldName,
                    ExtraValue = extra,
                    Fingerprint = fingerprint,
                    IsFavorite = false,
                    CollectTime = DateTime.Now,
                    IsSynced = false
                });
            }

            CrawlContext.Log($"本次解析到 {nodes.Count()} 个列表节点，累计有效条目 {sink.Count} 条");
            return Task.CompletedTask;
        }

        private static string Pick(ISelectable node, string xpath)
        {
            if (node == null || string.IsNullOrWhiteSpace(xpath))
            {
                return null;
            }
            try
            {
                return node.Select(Selectors.XPath(xpath))?.Value;
            }
            catch
            {
                return null;
            }
        }

        internal static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }
            return BlankRegex.Replace(value.Replace('\u00a0', ' '), " ").Trim();
        }

        internal static string ToAbsoluteUrl(string entryUrl, string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return string.Empty;
            }
            if (Uri.TryCreate(url, UriKind.Absolute, out var abs))
            {
                return abs.ToString();
            }
            if (Uri.TryCreate(entryUrl, UriKind.Absolute, out var baseUri) &&
                Uri.TryCreate(baseUri, url, out var combined))
            {
                return combined.ToString();
            }
            return url;
        }

        internal static string Fingerprint(string title, string url)
        {
            var raw = $"{(title ?? string.Empty).Trim().ToLowerInvariant()}|{(url ?? string.Empty).Trim().ToLowerInvariant()}";
            using (var md5 = MD5.Create())
            {
                var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(raw));
                return string.Concat(bytes.Select(b => b.ToString("x2")));
            }
        }
    }

    public class CrawlRunResult
    {
        public List<CrawlRecord> Records { get; set; } = new List<CrawlRecord>();
        public int DuplicateCount { get; set; }
        public string Error { get; set; }
        public bool Succeeded => string.IsNullOrEmpty(Error);
    }

    /// <summary>
    /// 网页数据采集引擎：基于 DotnetSpider 完成采集、清洗、去重
    /// </summary>
    public static class WebCrawlerEngine
    {
        private static readonly object Gate = new object();

        /// <summary>
        /// 采集指定站点，返回本次新增（已去重、已清洗）的条目
        /// </summary>
        public static CrawlRunResult Run(CrawlSiteConfig config, Action<string> log = null)
        {
            var result = new CrawlRunResult();
            if (config == null)
            {
                result.Error = "站点配置为空";
                return result;
            }
            if (string.IsNullOrWhiteSpace(config.EntryUrl))
            {
                result.Error = "采集入口地址不能为空";
                return result;
            }

            lock (Gate)
            {
                CrawlContext.Config = config;
                CrawlContext.Sink = result.Records;
                CrawlContext.DuplicateCount = 0;
                CrawlContext.Log = log ?? (_ => { });

                try
                {
                    var builder = Builder.CreateDefaultBuilder<CrawlSpider>(x =>
                    {
                        x.EmptySleepTime = 5;
                        x.RetriedTimes = 2;
                        x.Depth = 0;
                    });
                    builder.UseDownloader<HttpClientDownloader>();
                    builder.UseQueueDistinctBfsScheduler<HashSetDuplicateRemover>();

                    var host = builder.Build();
                    var cts = new CancellationTokenSource();
                    host.StartAsync(cts.Token).Wait(TimeSpan.FromSeconds(40));

                    WaitForCompletion(result, TimeSpan.FromSeconds(90));

                    cts.Cancel();
                    try
                    {
                        host.StopAsync(CancellationToken.None).Wait(TimeSpan.FromSeconds(15));
                    }
                    catch
                    {
                        // 停止阶段的异常不影响已采集数据
                    }
                }
                catch (Exception ex)
                {
                    result.Error = Unwrap(ex).Message;
                }
                finally
                {
                    result.DuplicateCount = CrawlContext.DuplicateCount;
                    CrawlContext.Config = null;
                    CrawlContext.Sink = null;
                    CrawlContext.Log = _ => { };
                }
            }

            return result;
        }

        /// <summary>
        /// 等待采集完成：条目数量连续数秒不再增长即视为完成
        /// </summary>
        private static void WaitForCompletion(CrawlRunResult result, TimeSpan timeout)
        {
            var deadline = DateTime.Now.Add(timeout);
            var idleStart = DateTime.Now;
            var lastCount = -1;

            while (DateTime.Now < deadline)
            {
                Thread.Sleep(400);
                var count = result.Records.Count;
                if (count == lastCount)
                {
                    if ((DateTime.Now - idleStart).TotalSeconds >= 6)
                    {
                        return;
                    }
                }
                else
                {
                    lastCount = count;
                    idleStart = DateTime.Now;
                }
            }
            CrawlContext.Log?.Invoke("采集达到等待上限，返回已采集的数据");
        }

        private static Exception Unwrap(Exception ex)
        {
            var agg = ex as AggregateException;
            if (agg != null && agg.InnerExceptions.Count == 1)
            {
                return Unwrap(agg.InnerExceptions[0]);
            }
            return ex.InnerException != null ? Unwrap(ex.InnerException) : ex;
        }
    }
}
