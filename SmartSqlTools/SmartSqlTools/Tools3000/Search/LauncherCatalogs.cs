using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SmartSqlTools.Tools3000.Search
{
    /// <summary>
    /// 扫描开始菜单快捷方式，让启动器能按名字/拼音打开应用。
    /// </summary>
    public static class StartMenuAppScanner
    {
        private static readonly string[] SkipWords =
        {
            "uninstall", "卸载", "readme", "说明", "帮助", "help", "website", "官网", "更新日志", "changelog"
        };

        public static List<LauncherItem> Scan()
        {
            var result = new List<LauncherItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in GetFolders())
            {
                if (!Directory.Exists(folder))
                {
                    continue;
                }
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories);
                }
                catch
                {
                    continue;
                }
                foreach (var file in files)
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(name) || SkipWords.Any(w => name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        continue;
                    }
                    if (!seen.Add(name))
                    {
                        continue;
                    }
                    var modified = DateTime.MinValue;
                    try
                    {
                        modified = File.GetLastWriteTime(file);
                    }
                    catch
                    {
                    }
                    result.Add(new LauncherItem
                    {
                        Title = name,
                        Subtitle = "应用 · " + Path.GetDirectoryName(file),
                        Path = file,
                        Kind = "应用",
                        Type = LauncherTypeFilter.Program,
                        Extension = ".lnk",
                        Modified = modified
                    });
                }
            }
            return result.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static IEnumerable<string> GetFolders()
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Start Menu\Programs");
        }
    }

    /// <summary>
    /// 常用 Windows 设置页，按中文名、拼音和英文关键词都能搜到。
    /// </summary>
    public static class WindowsSettingsCatalog
    {
        private sealed class SettingEntry
        {
            public string Name;
            public string Uri;
            public string Keywords;
        }

        private static readonly SettingEntry[] Entries =
        {
            new SettingEntry { Name = "显示", Uri = "ms-settings:display", Keywords = "显示器 分辨率 缩放 亮度 多屏 display resolution" },
            new SettingEntry { Name = "声音", Uri = "ms-settings:sound", Keywords = "音量 扬声器 麦克风 输出 sound volume speaker" },
            new SettingEntry { Name = "通知和操作", Uri = "ms-settings:notifications", Keywords = "通知 横幅 提醒 notification" },
            new SettingEntry { Name = "电源和睡眠", Uri = "ms-settings:powersleep", Keywords = "电源 睡眠 休眠 电池 高性能 power sleep battery" },
            new SettingEntry { Name = "存储", Uri = "ms-settings:storagesense", Keywords = "磁盘 空间 清理 storage disk cleanup" },
            new SettingEntry { Name = "应用和功能", Uri = "ms-settings:appsfeatures", Keywords = "卸载 程序 应用 apps uninstall" },
            new SettingEntry { Name = "默认应用", Uri = "ms-settings:defaultapps", Keywords = "默认程序 打开方式 default apps" },
            new SettingEntry { Name = "启动应用", Uri = "ms-settings:startupapps", Keywords = "开机启动 自启 startup" },
            new SettingEntry { Name = "蓝牙和其他设备", Uri = "ms-settings:bluetooth", Keywords = "蓝牙 设备 配对 bluetooth device" },
            new SettingEntry { Name = "打印机和扫描仪", Uri = "ms-settings:printers", Keywords = "打印机 扫描仪 print scanner" },
            new SettingEntry { Name = "鼠标", Uri = "ms-settings:mousetouchpad", Keywords = "鼠标 指针 速度 mouse" },
            new SettingEntry { Name = "键盘", Uri = "ms-settings:keyboard", Keywords = "键盘 输入 keyboard" },
            new SettingEntry { Name = "触摸板", Uri = "ms-settings:devices-touchpad", Keywords = "触摸板 手势 touchpad" },
            new SettingEntry { Name = "网络状态", Uri = "ms-settings:network-status", Keywords = "网络 连接 状态 network" },
            new SettingEntry { Name = "WLAN", Uri = "ms-settings:network-wifi", Keywords = "无线 wifi 网络 wlan" },
            new SettingEntry { Name = "以太网", Uri = "ms-settings:network-ethernet", Keywords = "有线 网卡 以太网 ethernet" },
            new SettingEntry { Name = "VPN", Uri = "ms-settings:network-vpn", Keywords = "vpn 虚拟专用网络" },
            new SettingEntry { Name = "代理", Uri = "ms-settings:network-proxy", Keywords = "代理 proxy 网络" },
            new SettingEntry { Name = "移动热点", Uri = "ms-settings:network-mobilehotspot", Keywords = "热点 共享 网络 hotspot" },
            new SettingEntry { Name = "飞行模式", Uri = "ms-settings:network-airplanemode", Keywords = "飞行 离线 airplane" },
            new SettingEntry { Name = "日期和时间", Uri = "ms-settings:dateandtime", Keywords = "时间 日期 时区 date time" },
            new SettingEntry { Name = "语言和区域", Uri = "ms-settings:regionlanguage", Keywords = "语言 输入法 区域 language region" },
            new SettingEntry { Name = "Windows 更新", Uri = "ms-settings:windowsupdate", Keywords = "更新 补丁 升级 windows update" },
            new SettingEntry { Name = "个性化", Uri = "ms-settings:personalization", Keywords = "背景 桌面 personalization" },
            new SettingEntry { Name = "颜色", Uri = "ms-settings:colors", Keywords = "主题色 强调色 深色模式 浅色模式 color dark light" },
            new SettingEntry { Name = "主题", Uri = "ms-settings:themes", Keywords = "主题 壁纸 theme" },
            new SettingEntry { Name = "锁屏界面", Uri = "ms-settings:lockscreen", Keywords = "锁屏 屏幕保护 lockscreen" },
            new SettingEntry { Name = "任务栏", Uri = "ms-settings:taskbar", Keywords = "任务栏 托盘 taskbar" },
            new SettingEntry { Name = "隐私", Uri = "ms-settings:privacy", Keywords = "隐私 权限 privacy" },
            new SettingEntry { Name = "摄像头", Uri = "ms-settings:privacy-webcam", Keywords = "摄像头 相机 权限 camera" },
            new SettingEntry { Name = "麦克风", Uri = "ms-settings:privacy-microphone", Keywords = "麦克风 录音 权限 microphone" },
            new SettingEntry { Name = "游戏", Uri = "ms-settings:gaming-gamebar", Keywords = "游戏 录制 游戏栏 game bar" },
            new SettingEntry { Name = "辅助功能", Uri = "ms-settings:easeofaccess", Keywords = "辅助 无障碍 放大镜 讲述人 accessibility" },
            new SettingEntry { Name = "文件夹选项", Uri = "ms-settings:folders", Keywords = "资源管理器 文件夹 选项 显示隐藏文件 explorer" },
            new SettingEntry { Name = "开发者选项", Uri = "ms-settings:developers", Keywords = "开发者 调试 远程桌面 developer" },
            new SettingEntry { Name = "系统信息", Uri = "ms-settings:about", Keywords = "系统 版本 设备 关于 about system" },
            new SettingEntry { Name = "远程桌面", Uri = "ms-settings:remotedesktop", Keywords = "远程 桌面 rdp remote desktop" },
            new SettingEntry { Name = "程序和功能", Uri = "ms-settings:appsfeatures", Keywords = "控制面板 程序 卸载 programs features" }
        };

        public static List<LauncherItem> Create()
        {
            return Entries.Select(x => new LauncherItem
            {
                Title = x.Name,
                Subtitle = "系统设置 · " + x.Keywords,
                Path = x.Uri,
                Kind = "设置",
                Type = LauncherTypeFilter.Program,
                Extension = ".setting"
            }).ToList();
        }
    }
}
