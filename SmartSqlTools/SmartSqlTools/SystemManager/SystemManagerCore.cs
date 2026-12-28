using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace SmartSqlTools.SystemManager
{
    public sealed class ShellResult
    {
        public int ExitCode { get; set; }
        public string StandardOutput { get; set; }
        public string StandardError { get; set; }
        public bool TimedOut { get; set; }
        public bool Cancelled { get; set; }
        public string Text
        {
            get
            {
                var sb = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(StandardOutput)) sb.AppendLine(StandardOutput.Trim());
                if (!string.IsNullOrWhiteSpace(StandardError)) sb.AppendLine(StandardError.Trim());
                return sb.ToString().Trim();
            }
        }
        public bool Success { get { return ExitCode == 0 && !TimedOut && !Cancelled; } }
    }

    /// <summary>
    /// 外进程执行器。PowerShell 用 -EncodedCommand，参数只经环境变量传入，避免拼接注入。
    /// </summary>
    public static class ShellRunner
    {
        public static ShellResult Run(string fileName, string arguments, int timeoutMs = 60000,
            IDictionary<string, string> environment = null, CancellationToken token = default(CancellationToken))
        {
            return RunCore(fileName, arguments, timeoutMs, environment, token, Encoding.Default, null);
        }

        public static ShellResult RunStreaming(string fileName, string arguments, int timeoutMs,
            IDictionary<string, string> environment, Action<string> onLine, CancellationToken token)
        {
            return RunCore(fileName, arguments, timeoutMs, environment, token, Encoding.Default, onLine);
        }

        public static ShellResult PowerShell(string script, IDictionary<string, string> arguments = null,
            int timeoutMs = 120000, CancellationToken token = default(CancellationToken))
        {
            return RunPowerShellCore(script, arguments, timeoutMs, token, null);
        }

        public static ShellResult PowerShellStreaming(string script, IDictionary<string, string> arguments,
            int timeoutMs, Action<string> onLine, CancellationToken token)
        {
            return RunPowerShellCore(script, arguments, timeoutMs, token, onLine);
        }

        private static ShellResult RunPowerShellCore(string script, IDictionary<string, string> arguments,
            int timeoutMs, CancellationToken token, Action<string> onLine)
        {
            var prefix = "$ProgressPreference='SilentlyContinue';"
                + "$ErrorActionPreference='Stop';"
                + "$OutputEncoding=[Console]::OutputEncoding=[Text.Encoding]::UTF8;";
            var fullScript = prefix + Environment.NewLine + (script ?? string.Empty);
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(fullScript));
            var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"System32\WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(exe)) exe = "powershell.exe";
            var args = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded;
            return RunCore(exe, args, timeoutMs, arguments, token, new UTF8Encoding(false), onLine);
        }

        private static ShellResult RunCore(string fileName, string arguments, int timeoutMs,
            IDictionary<string, string> environment, CancellationToken token, Encoding outputEncoding,
            Action<string> onLine)
        {
            var result = new ShellResult();
            var process = new Process();
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments ?? string.Empty,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = outputEncoding,
                    StandardErrorEncoding = outputEncoding,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                };
                if (environment != null)
                {
                    foreach (var pair in environment)
                    {
                        if (pair.Value == null) continue;
                        psi.EnvironmentVariables[pair.Key] = pair.Value;
                    }
                }

                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    process.StartInfo = psi;
                    if (onLine != null)
                    {
                        process.OutputDataReceived += (s, e) =>
                        {
                            if (e.Data == null) return;
                            lock (stdout) stdout.AppendLine(e.Data);
                            try { onLine(e.Data); } catch { }
                        };
                        process.ErrorDataReceived += (s, e) =>
                        {
                            if (e.Data == null) return;
                            lock (stderr) stderr.AppendLine(e.Data);
                            try { onLine(e.Data); } catch { }
                        };
                    }

                    process.Start();
                    if (onLine != null)
                    {
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                    }
                    else
                    {
                        var outputTask = process.StandardOutput.ReadToEndAsync();
                        var errorTask = process.StandardError.ReadToEndAsync();
                        var exited = process.WaitForExit(timeoutMs);
                        if (!exited)
                        {
                            result.TimedOut = true;
                            TryKill(process);
                        }
                        Task.WaitAll(new Task[] { outputTask, errorTask }, 5000);
                        stdout.Append(outputTask.Status == TaskStatus.RanToCompletion ? outputTask.Result : string.Empty);
                        stderr.Append(errorTask.Status == TaskStatus.RanToCompletion ? errorTask.Result : string.Empty);
                        if (exited) result.ExitCode = process.ExitCode;
                        result.StandardOutput = stdout.ToString();
                        result.StandardError = stderr.ToString();
                        return result;
                    }

                    var done = process.WaitForExit(timeoutMs);
                    if (!done)
                    {
                        result.TimedOut = true;
                        TryKill(process);
                        process.WaitForExit(3000);
                    }
                    else
                    {
                        result.ExitCode = process.ExitCode;
                    }

                    var spin = Stopwatch.StartNew();
                    while (spin.ElapsedMilliseconds < 1500)
                    {
                        try
                        {
                            if (process.HasExited) break;
                        }
                        catch { break; }
                        Thread.Sleep(20);
                    }
                    result.StandardOutput = stdout.ToString();
                    result.StandardError = stderr.ToString();
                    try { if (process.HasExited) result.ExitCode = process.ExitCode; } catch { }
                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                TryKill(process);
                return result;
            }
            catch (Exception ex)
            {
                result.StandardError = ex.Message;
                result.ExitCode = -1;
                return result;
            }
            finally
            {
                try { process.Dispose(); } catch { }
            }
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited) process.Kill();
            }
            catch
            {
            }
        }

        public static List<T> ParseJsonList<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<T>();
            var text = json.Trim();
            try
            {
                if (text.StartsWith("["))
                {
                    return JsonConvert.DeserializeObject<List<T>>(text) ?? new List<T>();
                }
                if (text.StartsWith("{"))
                {
                    var one = JsonConvert.DeserializeObject<T>(text);
                    return one == null ? new List<T>() : new List<T> { one };
                }
            }
            catch
            {
            }
            return new List<T>();
        }

        public static T ParseJsonObject<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonConvert.DeserializeObject<T>(json.Trim());
            }
            catch
            {
                return null;
            }
        }
    }

    public static class Wmi
    {
        public static List<Dictionary<string, object>> Query(string query, string scope = @"root\cimv2")
        {
            var list = new List<Dictionary<string, object>>();
            try
            {
                using (var searcher = new ManagementObjectSearcher(scope, query))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject item in results)
                    {
                        var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        foreach (PropertyData property in item.Properties)
                        {
                            try { row[property.Name] = property.Value; } catch { }
                        }
                        list.Add(row);
                        try { item.Dispose(); } catch { }
                    }
                }
            }
            catch
            {
            }
            return list;
        }

        public static Dictionary<string, object> First(string query, string scope = @"root\cimv2")
        {
            return Query(query, scope).FirstOrDefault();
        }

        public static string Str(Dictionary<string, object> row, string key)
        {
            if (row == null) return string.Empty;
            object value;
            return row.TryGetValue(key, out value) && value != null ? value.ToString() : string.Empty;
        }

        public static long Long(Dictionary<string, object> row, string key)
        {
            object value;
            if (row == null || !row.TryGetValue(key, out value) || value == null) return 0;
            try { return Convert.ToInt64(value, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        public static int Int(Dictionary<string, object> row, string key)
        {
            return (int)Long(row, key);
        }

        public static bool Bool(Dictionary<string, object> row, string key)
        {
            object value;
            if (row == null || !row.TryGetValue(key, out value) || value == null) return false;
            try
            {
                if (value is bool) return (bool)value;
                return Convert.ToInt32(value, CultureInfo.InvariantCulture) != 0;
            }
            catch { return false; }
        }

        public static DateTime? Date(Dictionary<string, object> row, string key)
        {
            object value;
            if (row == null || !row.TryGetValue(key, out value) || value == null) return null;
            try
            {
                return ManagementDateTimeConverter.ToDateTime(value.ToString());
            }
            catch
            {
                DateTime parsed;
                return DateTime.TryParse(value.ToString(), out parsed) ? (DateTime?)parsed : null;
            }
        }

        public static string Escape(string text)
        {
            return (text ?? string.Empty).Replace("\\", "\\\\").Replace("'", "\\'");
        }
    }

    public static class RegistryUtil
    {
        public static RegistryKey BaseKey(string hive)
        {
            return string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase)
                ? Registry.LocalMachine
                : Registry.CurrentUser;
        }

        public static object ReadValue(string hive, string path, string name, object fallback = null)
        {
            try
            {
                using (var key = BaseKey(hive).OpenSubKey(path))
                {
                    if (key == null) return fallback;
                    return key.GetValue(name, fallback, RegistryValueOptions.DoNotExpandEnvironmentNames);
                }
            }
            catch
            {
                return fallback;
            }
        }

        public static string ReadString(string hive, string path, string name, string fallback = "")
        {
            var value = ReadValue(hive, path, name, fallback);
            return value == null ? fallback : value.ToString();
        }

        public static int ReadInt(string hive, string path, string name, int fallback = 0)
        {
            var value = ReadValue(hive, path, name, fallback);
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); } catch { return fallback; }
        }

        public static bool ValueExists(string hive, string path, string name)
        {
            try
            {
                using (var key = BaseKey(hive).OpenSubKey(path))
                {
                    return key != null && key.GetValueNames().Any(x => string.Equals(x, name,
                        StringComparison.OrdinalIgnoreCase));
                }
            }
            catch
            {
                return false;
            }
        }

        public static RegistryValueKind GetValueKind(string hive, string path, string name,
            RegistryValueKind fallback = RegistryValueKind.String)
        {
            try
            {
                using (var key = BaseKey(hive).OpenSubKey(path))
                {
                    if (key == null) return fallback;
                    return key.GetValueKind(name);
                }
            }
            catch
            {
                return fallback;
            }
        }

        public static bool WriteValue(string hive, string path, string name, object value,
            RegistryValueKind kind = RegistryValueKind.String)
        {
            try
            {
                using (var key = BaseKey(hive).CreateSubKey(path))
                {
                    if (key == null) return false;
                    key.SetValue(name, value, kind);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool DeleteValue(string hive, string path, string name)
        {
            try
            {
                using (var key = BaseKey(hive).OpenSubKey(path, true))
                {
                    if (key == null) return false;
                    key.DeleteValue(name, false);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool DeleteKey(string hive, string path, bool recursive = false)
        {
            try
            {
                BaseKey(hive).DeleteSubKeyTree(path, false);
                return true;
            }
            catch
            {
                try
                {
                    if (!recursive) return false;
                    using (var key = BaseKey(hive).OpenSubKey(path, true))
                    {
                        if (key != null) key.DeleteSubKeyTree(string.Empty, false);
                        return true;
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        public static string ResolveIndirectString(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            if (!value.StartsWith("@", StringComparison.Ordinal)) return value;
            var buffer = new StringBuilder(2048);
            try
            {
                var hr = SHLoadIndirectString(value, buffer, buffer.Capacity, IntPtr.Zero);
                return hr == 0 ? buffer.ToString() : value;
            }
            catch
            {
                return value;
            }
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int SHLoadIndirectString(string source, StringBuilder output, int length, IntPtr reserved);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam,
            uint flags, uint timeout, out IntPtr result);

        public static void BroadcastSettingChange()
        {
            try
            {
                IntPtr result;
                SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "Environment", 0x0002, 3000, out result);
            }
            catch
            {
            }
        }
    }

    public static class SystemManagerFormat
    {
        public static string Bytes(long bytes)
        {
            if (bytes < 0) return "0 B";
            string[] units = { "B", "KB", "MB", "GB", "TB", "PB" };
            double value = bytes;
            var index = 0;
            while (value >= 1024 && index < units.Length - 1)
            {
                value /= 1024;
                index++;
            }
            return value.ToString(index == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[index];
        }

        public static string Duration(TimeSpan span)
        {
            if (span.TotalDays >= 1)
            {
                return string.Format("{0} 天 {1} 小时 {2} 分", (int)span.TotalDays, span.Hours, span.Minutes);
            }
            if (span.TotalHours >= 1)
            {
                return string.Format("{0} 小时 {1} 分", (int)span.TotalHours, span.Minutes);
            }
            return string.Format("{0} 分", Math.Max(0, (int)span.TotalMinutes));
        }

        public static string Date(DateTime? value)
        {
            return value.HasValue ? value.Value.ToString("yyyy-MM-dd HH:mm:ss") : "";
        }

        public static string SafeFileName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            return name;
        }
    }

    public static class SystemManagerConfigService
    {
        private static readonly object SyncRoot = new object();

        public static string SettingsPath
        {
            get { return Path.Combine(IntegrityService.DataDirectory, "settings.json"); }
        }

        public static SystemManagerSettings Load()
        {
            lock (SyncRoot)
            {
                try
                {
                    if (File.Exists(SettingsPath))
                    {
                        return JsonConvert.DeserializeObject<SystemManagerSettings>(File.ReadAllText(SettingsPath))
                            ?? new SystemManagerSettings();
                    }
                }
                catch
                {
                }
                return new SystemManagerSettings();
            }
        }

        public static void Save(SystemManagerSettings settings)
        {
            lock (SyncRoot)
            {
                try
                {
                    var json = JsonConvert.SerializeObject(settings ?? new SystemManagerSettings(), Formatting.Indented);
                    var tmp = SettingsPath + ".tmp";
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    if (File.Exists(SettingsPath))
                    {
                        var bak = SettingsPath + ".bak";
                        try
                        {
                            File.Replace(tmp, SettingsPath, bak, true);
                            if (File.Exists(bak)) File.Delete(bak);
                            return;
                        }
                        catch
                        {
                        }
                    }
                    if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
                    File.Move(tmp, SettingsPath);
                }
                catch
                {
                }
            }
        }
    }

    /// <summary>
    /// 受保护进程名单：严格遵守用户约束，绝不结束 tac / qoder / XLSmart / 天禧相关进程。
    /// </summary>
    public static class ProcessGuard
    {
        private static readonly HashSet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tac-server", "tac-cli", "tac", "qodercli", "qoder", "node",
            "XLSmartTray", "XLSmartUI", "XLSmartService", "XLSmart",
            "天禧", "tianxi", "xlagent", "xlAgentSbxOnline",
            "system", "idle", "csrss", "wininit", "winlogon", "services", "lsass", "smss",
            "svchost", "explorer", "dwm", "fontdrvhost", "ctfmon", "sihost", "taskhostw",
            "audiodg", "spoolsv", "searchindexer", "wmiprvse", "dllhost", "conhost"
        };

        public static bool IsProtected(string processName, int pid, out string reason)
        {
            reason = string.Empty;
            var name = (processName ?? string.Empty).Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            if (Protected.Contains(name))
            {
                reason = "受保护进程或系统关键进程，不允许结束。";
                return true;
            }
            if (pid == Process.GetCurrentProcess().Id)
            {
                reason = "不能结束 SmartSqlTools 自身。";
                return true;
            }
            if (pid <= 4)
            {
                reason = "系统空闲/内核进程，不允许结束。";
                return true;
            }
            return false;
        }

        /// <summary>只按进程名判断是否属于受保护名单（不涉及 PID）。</summary>
        public static bool IsProtectedName(string processName)
        {
            var name = (processName ?? string.Empty).Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            return Protected.Contains(name);
        }

        public static bool IsElevationCritical(string exeName)
        {
            var name = (exeName ?? string.Empty).Trim().ToLowerInvariant();
            if (name.EndsWith(".exe")) name = name.Substring(0, name.Length - 4);
            return name == "consent" || name == "explorer" || name == "svchost" || name == "csrss"
                || name == "winlogon" || name == "lsass" || name == "services" || name == "wininit"
                || name == "smss" || name == "logonui" || name == "userinit";
        }
    }
}
