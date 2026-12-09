using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 管理员权限检测与“以管理员身份重启”。
    /// 未提权时被控端无法向管理员窗口注入输入，界面需要明确提示。
    /// </summary>
    public static class ElevationHelper
    {
        private static bool? _isElevated;

        public static bool IsElevated
        {
            get
            {
                if (_isElevated.HasValue)
                {
                    return _isElevated.Value;
                }
                var elevated = false;
                try
                {
                    using (var identity = WindowsIdentity.GetCurrent())
                    {
                        var principal = new WindowsPrincipal(identity);
                        elevated = principal.IsInRole(WindowsBuiltInRole.Administrator);
                    }
                }
                catch
                {
                    elevated = false;
                }
                _isElevated = elevated;
                return elevated;
            }
        }

        /// <summary>
        /// 重启当前程序并请求提升；用户取消 UAC 时返回 false。
        /// </summary>
        public static bool RestartElevated(out string error)
        {
            error = string.Empty;
            try
            {
                var processPath = Process.GetCurrentProcess().MainModule.FileName;
                var arguments = BuildArguments();
                var info = new ProcessStartInfo
                {
                    FileName = processPath,
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                };
                Process.Start(info);
                return true;
            }
            catch (Win32Exception ex)
            {
                error = ex.NativeErrorCode == 1223 ? "已取消管理员授权" : ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string BuildArguments()
        {
            var args = Environment.GetCommandLineArgs();
            if (args == null || args.Length <= 1)
            {
                return string.Empty;
            }
            var builder = new System.Text.StringBuilder();
            for (var i = 1; i < args.Length; i++)
            {
                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }
                builder.Append('"').Append((args[i] ?? string.Empty).Replace("\"", "\\\"")).Append('"');
            }
            return builder.ToString();
        }
    }
}
