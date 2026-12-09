using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using SmartSqlTools.Framework;
using SmartSqlTools.Framework.SqliteModel;
using SmartSqlTools.Helper;

namespace SmartSqlTools.Views.Crawler
{
    /// <summary>
    /// 采集站点新增/编辑
    /// </summary>
    public partial class CrawlSiteEditView
    {
        /// <summary>
        /// 保存后通知主界面刷新
        /// </summary>
        public event Action Saved;

        /// <summary>
        /// 待编辑的站点，null 表示新增
        /// </summary>
        public CrawlSiteConfig EditingSite { get; set; }

        public CrawlSiteEditView()
        {
            InitializeComponent();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (EditingSite == null)
            {
                return;
            }
            Title = "修改采集站点";
            TextSiteName.Text = EditingSite.SiteName;
            TextCategory.Text = EditingSite.Category;
            TextEntryUrl.Text = EditingSite.EntryUrl;
            TextListXPath.Text = EditingSite.ListXPath;
            TextTitleXPath.Text = EditingSite.TitleXPath;
            TextUrlXPath.Text = EditingSite.UrlXPath;
            TextSummaryXPath.Text = EditingSite.SummaryXPath;
            TextAuthorXPath.Text = EditingSite.AuthorXPath;
            TextExtraXPath.Text = EditingSite.ExtraXPath;
            TextExtraFieldName.Text = EditingSite.ExtraFieldName;
            TextMaxItems.Text = EditingSite.MaxItems.ToString();
            TextTableSuffix.Text = EditingSite.TableSuffix;
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var siteName = TextSiteName.Text.Trim();
            var entryUrl = TextEntryUrl.Text.Trim();
            if (string.IsNullOrEmpty(siteName) || string.IsNullOrEmpty(entryUrl))
            {
                TextErrorMsg.Visibility = Visibility.Visible;
                return;
            }
            if (!Uri.TryCreate(entryUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                Oops.Oh("入口地址需要是 http 或 https 开头的完整网址");
                return;
            }

            var maxItems = 0;
            if (!string.IsNullOrWhiteSpace(TextMaxItems.Text))
            {
                int.TryParse(TextMaxItems.Text.Trim(), out maxItems);
            }

            var category = TextCategory.Text.Trim();
            if (string.IsNullOrEmpty(category))
            {
                category = "默认分组";
            }

            var sqLiteInstance = SQLiteHelper.GetInstance();
            if (EditingSite == null)
            {
                var exists = sqLiteInstance.GetList<CrawlSiteConfig>()
                    .Any(x => x.SiteName == siteName);
                if (exists)
                {
                    Oops.Oh("已存在相同名称的采集站点");
                    return;
                }
                sqLiteInstance.db.Insert(new CrawlSiteConfig
                {
                    SiteName = siteName,
                    Category = category,
                    EntryUrl = entryUrl,
                    ListXPath = TextListXPath.Text.Trim(),
                    TitleXPath = TextTitleXPath.Text.Trim(),
                    UrlXPath = TextUrlXPath.Text.Trim(),
                    SummaryXPath = TextSummaryXPath.Text.Trim(),
                    AuthorXPath = TextAuthorXPath.Text.Trim(),
                    ExtraXPath = TextExtraXPath.Text.Trim(),
                    ExtraFieldName = TextExtraFieldName.Text.Trim(),
                    MaxItems = maxItems,
                    TableSuffix = TextTableSuffix.Text.Trim(),
                    IsEnabled = true,
                    CreateTime = DateTime.Now
                });
            }
            else
            {
                var exists = sqLiteInstance.GetList<CrawlSiteConfig>()
                    .Any(x => x.SiteName == siteName && x.SiteId != EditingSite.SiteId);
                if (exists)
                {
                    Oops.Oh("已存在相同名称的采集站点");
                    return;
                }
                var site = sqLiteInstance.FirstOrDefault<CrawlSiteConfig>(x => x.SiteId == EditingSite.SiteId);
                if (site == null)
                {
                    Oops.Oh("站点不存在，请刷新后重试");
                    return;
                }
                site.SiteName = siteName;
                site.Category = category;
                site.EntryUrl = entryUrl;
                site.ListXPath = TextListXPath.Text.Trim();
                site.TitleXPath = TextTitleXPath.Text.Trim();
                site.UrlXPath = TextUrlXPath.Text.Trim();
                site.SummaryXPath = TextSummaryXPath.Text.Trim();
                site.AuthorXPath = TextAuthorXPath.Text.Trim();
                site.ExtraXPath = TextExtraXPath.Text.Trim();
                site.ExtraFieldName = TextExtraFieldName.Text.Trim();
                site.MaxItems = maxItems;
                site.TableSuffix = TextTableSuffix.Text.Trim();
                sqLiteInstance.Update(site);
            }

            Saved?.Invoke();
            Close();
            Oops.Success("保存成功.");
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void TextMaxItems_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = e.Text.Any(c => !char.IsDigit(c));
        }
    }
}
