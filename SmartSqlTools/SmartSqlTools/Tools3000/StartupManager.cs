using System;
using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Win32;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 开机自启动：参考 Flow Launcher 的 AutoStartup，写入当前用户 Run 键。
    /// 使用 --minimized 让程序登录后直接隐藏到托盘。
    /// </summary>
    public static class StartupManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string ValueName = "SmartSqlTools";
        public const string MinimizedArgument = "--minimized";

        public static string ExecutablePath
        {
            get
            {
                try
                {
                    var processPath = Process.GetCurrentProcess().MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(processPath))
                    {
                        return processPath;
                    }
                }
                catch
                {
                }
                try
                {
                    var assembly = Assembly.GetEntryAssembly();
                    if (assembly != null)
                    {
                        return assembly.Location;
                    }
                }
                catch
                {
                }
                return string.Empty;
            }
        }

        public static string BuildCommand(string executablePath, bool minimized)
        {
            var path = (executablePath ?? string.Empty).Trim();
            if (path.Length == 0)
            {
                return string.Empty;
            }
            var command = "\"" + path + "\"";
            return minimized ? command + " " + MinimizedArgument : command;
        }

        public static bool IsElevated
        {
            get
            {
                try
                {
                    using (var identity = WindowsIdentity.GetCurrent())
                    {
                        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                    {
                        var value = key?.GetValue(ValueName) as string;
                        return !string.IsNullOrWhiteSpace(value);
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        public static bool SetEnabled(bool enabled)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null)
                    {
                        return false;
                    }
                    if (enabled)
                    {
                        var command = BuildCommand(ExecutablePath, true);
                        if (string.IsNullOrEmpty(command))
                        {
                            return false;
                        }
                        key.SetValue(ValueName, command, RegistryValueKind.String);
                    }
                    else if (key.GetValue(ValueName) != null)
                    {
                        key.DeleteValue(ValueName, false);
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 配置中的路径与当前 exe 不一致时（例如移动了程序目录），返回 false。
        /// </summary>
        public static bool PointsToCurrentExecutable
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                    {
                        var value = (key?.GetValue(ValueName) as string) ?? string.Empty;
                        var path = ExecutablePath;
                        return path.Length > 0 &&
                               value.IndexOf(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
                catch
                {
                    return false;
                }
            }
        }
    }
}
