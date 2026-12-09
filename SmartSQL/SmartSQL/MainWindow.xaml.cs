using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using HandyControl.Controls;
using HandyControl.Data;
using SmartSqlTools.Framework.PhysicalDataModel;
using SmartSqlTools.Models;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Media;
using SmartSqlTools.Framework;
using SmartSqlTools.Framework.SqliteModel;
using SmartSqlTools.Annotations;
using SmartSqlTools.DocUtils;
using SmartSqlTools.Framework.Const;
using SmartSqlTools.Helper;
using SmartSqlTools.UserControl;
using SmartSqlTools.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using FontAwesome = FontAwesome.WPF.FontAwesome;
using TabControl = System.Windows.Controls.TabControl;
using TabItem = System.Windows.Controls.TabItem;
using SmartSqlTools.Views.Category;

namespace SmartSqlTools
{
    public partial class MainWindow : INotifyPropertyChanged
    {

        public event PropertyChangedEventHandler PropertyChanged;

        [NotifyPropertyChangedInvocator]
        protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
        private ConnectConfigs SelectendConnection = null;

        #region

        public static readonly DependencyProperty TreeViewDataProperty = DependencyProperty.Register(
            "TreeViewData", typeof(List<TreeNodeItem>), typeof(MainWindow), new PropertyMetadata(default(List<TreeNodeItem>)));

        /// <summary>
        /// 左侧菜单数据
        /// </summary>
        public List<TreeNodeItem> TreeViewData
        {
            get => (List<TreeNodeItem>)GetValue(TreeViewDataProperty);
            set
            {
                SetValue(TreeViewDataProperty, value);
                OnPropertyChanged(nameof(TreeViewData));
            }
        }
        #endregion

        public MainWindow()
        {
            InitializeComponent();
            DataContext = this;
            // 本地助手需要在窗口句柄就绪后尽早初始化，保证全局热键/剪贴板监听可用
            SourceInitialized += (s, e) => UcTools3000View.EnsureInitialized();
        }

        /// <summary>
        /// 页面初始化加载
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void MainWindow_OnLoaded(object sender, RoutedEventArgs e)
        {
            var sqLiteHelper = SQLiteHelper.GetInstance();
            var connectConfigs = sqLiteHelper.GetList<ConnectConfigs>();
            SwitchMenu.ItemsSource = null;
            SwitchMenu.ItemsSource = connectConfigs;
            if (!connectConfigs.Any())
            {
                SwitchMenu.Header = @"新建连接";
            }
            UcMainBox.Content = new UcMainContent();
            UcTools3000View.EnsureInitialized();
        }

        /// <summary>
        /// 切换数据库连接
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void SwitchMenu_Click(object sender, RoutedEventArgs e)
        {
            LeftMenu.SelectedIndex = 0;
            var menuItem = (MenuItem)sender;
            var connectConfig = (ConnectConfigs)menuItem.DataContext;
            SwitchConnect(connectConfig);
        }

        /// <summary>
        /// 切换连接
        /// </summary>
        /// <param name="connectConfig"></param>
        public void SwitchConnect(ConnectConfigs connectConfig)
        {
            #region MyRegion
            SwitchMenu.Header = connectConfig.ConnectName;
            SelectendConnection = connectConfig;
            var sqLiteHelper = SQLiteHelper.GetInstance();
            sqLiteHelper.SetSysValue(SysConst.Sys_SelectedConnection, connectConfig.ConnectName);
            var connectConfigs = sqLiteHelper.GetList<ConnectConfigs>();
            SwitchMenu.ItemsSource = null;
            SwitchMenu.ItemsSource = connectConfigs;
            if (connectConfig.DbType == SqlSugar.DbType.Redis)
            {
                var redisMain = new UcMainRedis
                {
                    SelectedConnection = connectConfig
                };
                UcMainBox.Content = redisMain;
            }
            else
            {
                var contentMain = new UcMainContent();
                //加载主界面
                contentMain.PageLoad(connectConfig);
                UcMainBox.Content = contentMain;
            }
            #endregion
        }

        /// <summary>
        /// 分组管理
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void MenuGroup_OnClick(object sender, RoutedEventArgs e)
        {
            if (!(UcMainBox.Content is UcMainContent))
            {
                Oops.Oh("Redis数据库不支持分组管理");
                return;
            }
            var MainContent = ((UcMainContent)UcMainBox.Content);
            var selectDatabase = (DataBase)MainContent.SelectDatabase.SelectedItem;
            if (SelectendConnection == null || selectDatabase == null)
            {
                Oops.Oh("请选择数据库");
                return;
            }
            var group = new GroupsView();
            group.SelectedConnection = SelectendConnection;
            group.SelectedDataBase = selectDatabase.DbName;
            group.DbData = MainContent.MenuData;
            group.Owner = this;
            group.ChangeRefreshEvent += MainContent.ChangeRefreshMenuEvent;
            group.ShowDialog();
        }

        /// <summary>
        /// 标签管理
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void MenuTag_Click(object sender, RoutedEventArgs e)
        {
            if (!(UcMainBox.Content is UcMainContent))
            {
                Oops.Oh("Redis数据库不支持标签管理");
                return;
            }
            var MainContent = ((UcMainContent)UcMainBox.Content);
            var selectDatabase = (DataBase)MainContent.SelectDatabase.SelectedItem;
            if (SelectendConnection == null || selectDatabase == null)
            {
                Oops.Oh("请选择数据库");
                return;
            }
            var tags = new TagsView();
            tags.SelectedConnection = SelectendConnection;
            tags.SelectedDataBase = selectDatabase.DbName;
            tags.DbData = MainContent.MenuData;
            tags.Owner = this;
            tags.ShowDialog();
        }

        /// <summary>
        /// 全局设置
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void MenuSetting_OnClick(object sender, RoutedEventArgs e)
        {
            var set = new SettingWindow();
            set.Owner = this;
            set.ShowDialog();
        }

        /// <summary>
        /// 新建连接
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void SwitchMenu_OnClick(object sender, RoutedEventArgs e)
        {
            var menuItem = (MenuItem)sender;
            if (menuItem.Header.Equals("新建连接"))
            {
                var connect = new ConnectManage();
                connect.Owner = this;
                connect.ChangeRefreshEvent += SwitchConnect;
                connect.ShowDialog();
            }
        }

        /// <summary>
        /// 新建连接
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void AddConnect_OnClick(object sender, RoutedEventArgs e)
        {
            var connect = new ConnectManage();
            connect.Owner = this;
            connect.ChangeRefreshEvent += SwitchConnect;
            connect.ShowDialog();
        }

        /// <summary>
        /// 导出文档
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void ExportDoc_OnClick(object sender, RoutedEventArgs e)
        {
            if (!(UcMainBox.Content is UcMainContent))
            {
                Oops.Oh("Redis数据库不支持导出文档");
                return;
            }
            var MainContent = ((UcMainContent)UcMainBox.Content);
            var selectDatabase = (DataBase)MainContent.SelectDatabase.SelectedItem;
            if (SelectendConnection == null || selectDatabase == null)
            {
                Oops.Oh("请选择数据库");
                return;
            }
            var exportDoc = new ExportDoc
            {
                Owner = this,
                MenuData = MainContent.MenuData,
                SelectedConnection = SelectendConnection,
                SelectedDataBase = selectDatabase
            };
            exportDoc.ShowDialog();
        }

        /// <summary>
        /// 生成代码
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void GenCode_OnClick(object sender, RoutedEventArgs e)
        {
            if (!(UcMainBox.Content is UcMainContent))
            {
                Oops.Oh("Redis数据库不支持生成代码");
                return;
            }
            var MainContent = ((UcMainContent)UcMainBox.Content);
            var selectDatabase = (DataBase)MainContent.SelectDatabase.SelectedItem;
            if (SelectendConnection == null || selectDatabase == null)
            {
                Oops.Oh("请选择数据库");
                return;
            }
            var genCode = new GenCode
            {
                Owner = this,
                MenuData = MainContent.MenuData,
                SelectedConnection = SelectendConnection,
                SelectedDataBase = selectDatabase
            };
            genCode.ShowDialog();
        }

        /// <summary>
        /// 导入备注
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void ImportMark_OnClick(object sender, RoutedEventArgs e)
        {
            if (!(UcMainBox.Content is UcMainContent))
            {
                Oops.Oh("Redis数据库不支持导入备注");
                return;
            }
            var MainContent = ((UcMainContent)UcMainBox.Content);
            var selectDatabase = (DataBase)MainContent.SelectDatabase.SelectedItem;
            if (SelectendConnection == null || selectDatabase == null)
            {
                Oops.Oh("请选择数据库");
                return;
            }
            var importMark = new ImportMark();
            importMark.Owner = this;
            importMark.SelectedConnection = SelectendConnection;
            importMark.SelectedDataBase = selectDatabase;
            importMark.ShowDialog();
        }

        private void MenuManager_Selected(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded)
            {
                return;
            }
            ShowDock(DockUcManager);
        }

        /// <summary>
        /// 工具箱
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void MenuTool_Selected(object sender, RoutedEventArgs e)
        {
            UcMainTools.Content = new UcMainTools();
            ShowDock(DockUcTools);
        }

        private void MenuDbCompare_Selected(object sender, RoutedEventArgs e)
        {
            ShowDock(DockUcDbCompare);
        }

        private void MenuSite_Selected(object sender, RoutedEventArgs e)
        {
            ShowDock(DockUcSite);
        }

        private void MenuTools3000_Selected(object sender, RoutedEventArgs e)
        {
            ShowDock(DockUcTools3000);
        }

        /// <summary>
        /// 只显示指定内容面板。
        /// </summary>
        private void ShowDock(DockPanel target)
        {
            DockUcManager.Visibility = ReferenceEquals(target, DockUcManager)
                ? Visibility.Visible
                : Visibility.Collapsed;
            DockUcTools.Visibility = ReferenceEquals(target, DockUcTools)
                ? Visibility.Visible
                : Visibility.Collapsed;
            DockUcDbCompare.Visibility = ReferenceEquals(target, DockUcDbCompare)
                ? Visibility.Visible
                : Visibility.Collapsed;
            DockUcSite.Visibility = ReferenceEquals(target, DockUcSite)
                ? Visibility.Visible
                : Visibility.Collapsed;
            DockUcTools3000.Visibility = ReferenceEquals(target, DockUcTools3000)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        /// <summary>
        /// 供 Tools3000 的热键/手势从任意页面跳到本地助手。
        /// </summary>
        public void ShowTools3000View()
        {
            if (!IsLoaded)
            {
                return;
            }
            var index = LeftMenu.Items.IndexOf(MenuTools3000);
            if (index >= 0 && LeftMenu.SelectedIndex != index)
            {
                LeftMenu.SelectedIndex = index;
            }
            ShowDock(DockUcTools3000);
        }

        /// <summary>
        /// 供本地助手“返回”按钮回到库表管理。
        /// </summary>
        public void ShowManagerView()
        {
            if (!IsLoaded)
            {
                return;
            }
            var index = LeftMenu.Items.IndexOf(MenuManager);
            if (index >= 0 && LeftMenu.SelectedIndex != index)
            {
                LeftMenu.SelectedIndex = index;
            }
            ShowDock(DockUcManager);
        }
    }
}
