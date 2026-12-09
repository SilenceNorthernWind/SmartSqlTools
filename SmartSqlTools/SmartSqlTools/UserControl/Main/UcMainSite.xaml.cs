using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SmartSqlTools.Crawler;
using SmartSqlTools.Framework;
using SmartSqlTools.Framework.PhysicalDataModel;
using SmartSqlTools.Framework.SqliteModel;
using SmartSqlTools.Helper;
using SmartSqlTools.Views.Crawler;

namespace SmartSqlTools.UserControl
{
    /// <summary>
    /// 网站采集模块：基于 DotnetSpider 采集、清洗、去重，支持站点切换与收藏
    /// </summary>
    public partial class UcMainSite : BaseUserControl
    {
        #region 站点列表
        public static readonly DependencyProperty SiteListProperty = DependencyProperty.Register(
            "SiteList", typeof(List<CrawlSiteConfig>), typeof(UcMainSite), new PropertyMetadata(default(List<CrawlSiteConfig>)));

        public List<CrawlSiteConfig> SiteList
        {
            get => (List<CrawlSiteConfig>)GetValue(SiteListProperty);
            set
            {
                SetValue(SiteListProperty, value);
                OnPropertyChanged(nameof(SiteList));
            }
        }
        #endregion

        #region 采集记录
        public static readonly DependencyProperty RecordListProperty = DependencyProperty.Register(
            "RecordList", typeof(List<CrawlRecord>), typeof(UcMainSite), new PropertyMetadata(default(List<CrawlRecord>)));

        public List<CrawlRecord> RecordList
        {
            get => (List<CrawlRecord>)GetValue(RecordListProperty);
            set
            {
                SetValue(RecordListProperty, value);
                OnPropertyChanged(nameof(RecordList));
            }
        }
        #endregion

        private CrawlSiteConfig _selectedSite;
        private bool _busy;

        public UcMainSite()
        {
            InitializeComponent();
            DataContext = this;
        }

        private void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            BindSiteList();
            BindSyncConnection();
        }

        /// <summary>
        /// 重新加载左侧站点列表（新增/删除后调用）
        /// </summary>
        private void BindSiteList(int keepSiteId = 0)
        {
            if (keepSiteId == 0 && _selectedSite != null)
            {
                keepSiteId = _selectedSite.SiteId;
            }
            var sqLiteHelper = SQLiteHelper.GetInstance();
            var sites = sqLiteHelper.GetList<CrawlSiteConfig>();
            var records = sqLiteHelper.GetList<CrawlRecord>();
            foreach (var site in sites)
            {
                site.RecordCount = records.Count(x => x.SiteId == site.SiteId);
                site.FavoriteCount = records.Count(x => x.SiteId == site.SiteId && x.IsFavorite);
            }
            SiteList = sites.OrderBy(x => x.Category).ThenBy(x => x.SiteId).ToList();

            var restore = SiteList.FirstOrDefault(x => x.SiteId == keepSiteId) ?? SiteList.FirstOrDefault();
            MenuCategory.SelectedItem = restore;
            if (restore == null)
            {
                _selectedSite = null;
                RecordList = new List<CrawlRecord>();
                TextCurrentSite.Text = "采集记录";
                NoDataTip.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// 业务库连接下拉
        /// </summary>
        private void BindSyncConnection()
        {
            var sqLiteHelper = SQLiteHelper.GetInstance();
            var connectConfigs = sqLiteHelper.GetList<ConnectConfigs>();
            ComSyncConnect.ItemsSource = connectConfigs;

            var selectedName = sqLiteHelper.GetSysString(Framework.Const.SysConst.Sys_SelectedConnection);
            var selected = connectConfigs.FirstOrDefault(x => x.ConnectName == selectedName);
            ComSyncConnect.SelectedItem = selected ?? connectConfigs.FirstOrDefault();
        }

        private void MenuCategory_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded)
            {
                return;
            }
            var site = MenuCategory.SelectedItem as CrawlSiteConfig;
            if (site == null)
            {
                return;
            }
            _selectedSite = site;
            BindRecordList();
        }

        /// <summary>
        /// 加载当前站点的采集记录
        /// </summary>
        private void BindRecordList()
        {
            if (_selectedSite == null)
            {
                RecordList = new List<CrawlRecord>();
                return;
            }
            var onlyFavorite = CheckOnlyFavorite.IsChecked == true;
            var sqLiteHelper = SQLiteHelper.GetInstance();
            var records = sqLiteHelper.GetList<CrawlRecord>(x => x.SiteId == _selectedSite.SiteId);
            if (onlyFavorite)
            {
                records = records.Where(x => x.IsFavorite).ToList();
            }
            RecordList = records.OrderByDescending(x => x.CollectTime).ThenByDescending(x => x.RecordId).ToList();
            TableGrid.ItemsSource = RecordList;

            TextCurrentSite.Text = $"{_selectedSite.SiteName} - 采集记录";
            var favoriteCount = RecordList.Count(x => x.IsFavorite);
            TextStatus.Text = $"共 {RecordList.Count} 条，收藏 {favoriteCount} 条";
            NoDataTip.Visibility = RecordList.Any() ? Visibility.Collapsed : Visibility.Visible;
        }

        #region 站点维护

        private void BtnAddSite_Click(object sender, RoutedEventArgs e)
        {
            var view = new CrawlSiteEditView { Owner = Window.GetWindow(this) };
            view.Saved += () => BindSiteList();
            view.ShowDialog();
        }

        private void BtnEditSite_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedSite == null)
            {
                Oops.Oh("请先选择要修改的站点");
                return;
            }
            var view = new CrawlSiteEditView
            {
                Owner = Window.GetWindow(this),
                EditingSite = _selectedSite
            };
            view.Saved += () => BindSiteList(_selectedSite.SiteId);
            view.ShowDialog();
        }

        private void BtnDeleteSite_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedSite == null)
            {
                Oops.Oh("请先选择要删除的站点");
                return;
            }
            var confirm = HandyControl.Controls.MessageBox.Show(
                $"确定删除站点「{_selectedSite.SiteName}」及其采集记录吗？", "删除确认",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.OK)
            {
                return;
            }
            var siteId = _selectedSite.SiteId;
            var sqLiteHelper = SQLiteHelper.GetInstance();
            sqLiteHelper.Execute($"DELETE FROM CrawlRecord WHERE SiteId = {siteId}");
            sqLiteHelper.Execute($"DELETE FROM CrawlSiteConfig WHERE SiteId = {siteId}");
            _selectedSite = null;
            BindSiteList();
            Oops.Success("已删除");
        }

        #endregion

        #region 采集

        private async void BtnCollect_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                Oops.Oh("采集正在进行中，请稍候");
                return;
            }
            if (_selectedSite == null)
            {
                Oops.Oh("请先选择要采集的站点");
                return;
            }
            var site = _selectedSite;
            var siteId = site.SiteId;
            SetBusy(true, "正在采集，请稍候...");

            CrawlRunResult result = null;
            try
            {
                result = await Task.Run(() => WebCrawlerEngine.Run(site, msg =>
                {
                    Dispatcher.BeginInvoke(new Action(() => TextStatus.Text = msg));
                }));
            }
            catch (Exception ex)
            {
                Oops.Oh($"采集失败：{ex.Message}");
                SetBusy(false);
                return;
            }

            if (!result.Succeeded)
            {
                SetBusy(false);
                Oops.Oh($"采集失败：{result.Error}");
                return;
            }
            if (!result.Records.Any())
            {
                SetBusy(false);
                Oops.Oh($"未采集到新数据（已过滤重复 {result.DuplicateCount} 条），请检查 XPath 配置");
                return;
            }

            var sqLiteHelper = SQLiteHelper.GetInstance();
            sqLiteHelper.Add(result.Records);
            SetBusy(false);
            BindSiteList(siteId);
            Oops.Success($"采集完成：新增 {result.Records.Count} 条，过滤重复 {result.DuplicateCount} 条");
        }

        #endregion

        #region 收藏与记录操作

        private void BtnToggleFavorite_Click(object sender, RoutedEventArgs e)
        {
            var record = TableGrid.SelectedItem as CrawlRecord;
            if (record == null)
            {
                Oops.Oh("请先选择一条记录");
                return;
            }
            var sqLiteHelper = SQLiteHelper.GetInstance();
            var entity = sqLiteHelper.FirstOrDefault<CrawlRecord>(x => x.RecordId == record.RecordId);
            if (entity == null)
            {
                Oops.Oh("记录不存在，请刷新后重试");
                return;
            }
            entity.IsFavorite = !entity.IsFavorite;
            sqLiteHelper.Update(entity);
            var siteId = _selectedSite?.SiteId ?? 0;
            BindSiteList(siteId);
            Oops.Success(entity.IsFavorite ? "已收藏" : "已取消收藏");
        }

        private void BtnOpenRecord_Click(object sender, RoutedEventArgs e)
        {
            var record = TableGrid.SelectedItem as CrawlRecord;
            if (record == null || string.IsNullOrWhiteSpace(record.Url))
            {
                Oops.Oh("请先选择一条带链接的记录");
                return;
            }
            Process.Start(record.Url);
        }

        private void TableGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var record = TableGrid.SelectedItem as CrawlRecord;
            if (record == null || string.IsNullOrWhiteSpace(record.Url))
            {
                return;
            }
            Process.Start(record.Url);
        }

        private void BtnDeleteRecord_Click(object sender, RoutedEventArgs e)
        {
            var record = TableGrid.SelectedItem as CrawlRecord;
            if (record == null)
            {
                Oops.Oh("请先选择一条记录");
                return;
            }
            var sqLiteHelper = SQLiteHelper.GetInstance();
            sqLiteHelper.Execute($"DELETE FROM CrawlRecord WHERE RecordId = {record.RecordId}");
            var siteId = _selectedSite?.SiteId ?? 0;
            BindSiteList(siteId);
            Oops.Success("已删除");
        }

        private void CheckOnlyFavorite_Click(object sender, RoutedEventArgs e)
        {
            BindRecordList();
        }

        #endregion

        #region 写入业务库

        private void ComSyncConnect_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded)
            {
                return;
            }
            var connect = ComSyncConnect.SelectedItem as ConnectConfigs;
            if (connect == null)
            {
                ComSyncDatabase.ItemsSource = null;
                return;
            }
            var dbInstance = ExporterFactory.CreateInstance(connect.DbType, connect.DbMasterConnectString);
            var list = dbInstance.GetDatabases(connect.DefaultDatabase);
            ComSyncDatabase.ItemsSource = list;
            ComSyncDatabase.SelectedItem = list.FirstOrDefault(x => x.DbName == connect.DefaultDatabase)
                                           ?? list.FirstOrDefault();
        }

        private async void BtnSync_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                Oops.Oh("请等待当前操作完成");
                return;
            }
            if (_selectedSite == null)
            {
                Oops.Oh("请先选择站点");
                return;
            }
            var connect = ComSyncConnect.SelectedItem as ConnectConfigs;
            if (connect == null)
            {
                Oops.Oh("请先选择业务库连接");
                return;
            }
            var database = ComSyncDatabase.SelectedItem as DataBase;
            if (database == null)
            {
                Oops.Oh("请先选择目标数据库");
                return;
            }

            var records = RecordList.Where(x => !x.IsSynced).ToList();
            if (!records.Any())
            {
                Oops.Oh("当前站点没有待写入的记录");
                return;
            }

            var site = _selectedSite;
            var tableName = CrawlSyncService.ResolveTableName(site);
            SetBusy(true, $"正在写入 {tableName} ...");

            string error = null;
            var count = 0;
            await Task.Run(() =>
            {
                count = CrawlSyncService.Write(records, connect, database.DbName, tableName, out error);
            });
            SetBusy(false);

            if (count <= 0)
            {
                Oops.Oh($"写入失败：{error ?? "未写入任何数据"}");
                return;
            }

            var ids = records.Select(x => x.RecordId).ToList();
            var sqLiteHelper = SQLiteHelper.GetInstance();
            foreach (var id in ids)
            {
                sqLiteHelper.Execute($"UPDATE CrawlRecord SET IsSynced = 1 WHERE RecordId = {id}");
            }
            BindSiteList(site.SiteId);
            Oops.Success($"已写入 {count} 条记录到 {database.DbName}.{tableName}");
        }

        #endregion

        private void SetBusy(bool busy, string status = null)
        {
            _busy = busy;
            BtnCollect.IsEnabled = !busy;
            LoadingLine.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (status != null)
            {
                TextStatus.Text = status;
            }
        }
    }
}
