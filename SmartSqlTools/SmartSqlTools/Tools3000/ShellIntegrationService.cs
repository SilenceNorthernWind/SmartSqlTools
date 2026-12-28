using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 资源管理器右键菜单注册，参考 PowerToys Shell 扩展的“只写自己的键、可完整注销”原则。
    /// 使用 HKCU\Software\Classes 静态谓词，无需注册 COM DLL，卸载/升级不会留下孤儿 CLSID。
    /// </summary>
    public static class ShellIntegrationService
    {
        private const string SearchKey = @"Software\Classes\Directory\shell\SmartSqlToolsSearch";
        private const string SearchBackgroundKey = @"Software\Classes\Directory\Background\shell\SmartSqlToolsSearch";
        private const string SearchDriveKey = @"Software\Classes\Drive\shell\SmartSqlToolsSearch";
        private const string PreviewKey = @"Software\Classes\*\shell\SmartSqlToolsPreview";

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(SearchKey))
                    {
                        return key != null;
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        public static string ExecutablePath
        {
            get
            {
                try
                {
                    var path = Process.GetCurrentProcess().MainModule?.FileName;
                    return string.IsNullOrWhiteSpace(path)
                        ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SmartSqlTools.exe")
                        : path;
                }
                catch
                {
                    return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SmartSqlTools.exe");
                }
            }
        }

        /// <summary>
        /// 开启/关闭右键菜单。preview 控制是否给所有文件增加“预览”项。
        /// </summary>
        public static void Apply(bool enabled, bool preview)
        {
            if (enabled)
            {
                RegisterVerb(SearchKey, "用 SmartSqlTools 搜索此位置", "--launcher-path \"%V\"");
                RegisterVerb(SearchBackgroundKey, "用 SmartSqlTools 搜索此位置", "--launcher-path \"%V\"");
                RegisterVerb(SearchDriveKey, "用 SmartSqlTools 搜索此磁盘", "--launcher-path \"%V\"");
                if (preview)
                {
                    RegisterVerb(PreviewKey, "用 SmartSqlTools 预览", "--preview \"%1\"");
                }
                else
                {
                    DeleteTree(PreviewKey);
                }
            }
            else
            {
                DeleteTree(SearchKey);
                DeleteTree(SearchBackgroundKey);
                DeleteTree(SearchDriveKey);
                DeleteTree(PreviewKey);
            }
        }

        private static void RegisterVerb(string path, string title, string arguments)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(path))
            {
                if (key == null)
                {
                    return;
                }
                key.SetValue(null, title);
                key.SetValue("Icon", ExecutablePath);
                using (var command = key.CreateSubKey("command"))
                {
                    command?.SetValue(null, "\"" + ExecutablePath + "\" " + arguments);
                }
            }
        }

        private static void DeleteTree(string path)
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, false);
            }
            catch
            {
            }
        }
    }
}
