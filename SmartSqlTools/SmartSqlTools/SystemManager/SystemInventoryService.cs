using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;

namespace SmartSqlTools.SystemManager
{
    /// <summary>
    /// 命令解析与快捷方式解析的共享工具。只做只读解析，不执行任何命令。
    /// </summary>
    public static class CommandLineUtil
    {
        /// <summary>从命令行中取出可执行文件路径（去掉引号与参数）。</summary>
        public static string ResolveExecutable(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return string.Empty;
            var text = Environment.ExpandEnvironmentVariables(command.Trim());

            // 注册表里常见 \SystemRoot\System32\... 或 "%SystemRoot%\..."
            if (text.StartsWith("\\SystemRoot\\", StringComparison.OrdinalIgnoreCase))
            {
                text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    text.Substring("\\SystemRoot\\".Length));
            }

            if (text.StartsWith("\""))
            {
                var close = text.IndexOf('"', 1);
                if (close > 1) return text.Substring(1, close - 1).Trim();
            }

            // 未加引号且路径包含空格：截到 .exe 为止
            var exeIndex = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIndex > 0)
            {
                var candidate = text.Substring(0, exeIndex + 4).Trim();
                if (candidate.IndexOf(' ') > 0 && candidate.IndexOf('\\') > 0)
                {
                    return candidate;
                }
            }

            var space = text.IndexOf(' ');
            var first = space > 0 ? text.Substring(0, space) : text;
            first = first.Trim('"');
            if (first.IndexOf('\\') < 0 && !first.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                // 只是名字（如 notepad），交给 PATH
                return first;
            }
            return first;
        }

        /// <summary>把命令行拆成“程序”和“参数”，遵循 Windows 的引号规则。</summary>
        public static void SplitCommand(string command, out string fileName, out string arguments)
        {
            fileName = string.Empty;
            arguments = string.Empty;
            if (string.IsNullOrWhiteSpace(command)) return;
            var text = Environment.ExpandEnvironmentVariables(command.Trim());
            if (text.StartsWith("\""))
            {
                var close = text.IndexOf('"', 1);
                if (close > 1)
                {
                    fileName = text.Substring(1, close - 1);
                    arguments = text.Substring(close + 1).Trim();
                    return;
                }
            }
            var space = text.IndexOf(' ');
            if (space > 0)
            {
                fileName = text.Substring(0, space);
                arguments = text.Substring(space + 1).Trim();
            }
            else
            {
                fileName = text;
            }
        }

        /// <summary>解析 .lnk 的目标与参数；失败时返回空并保留原路径。</summary>
        public static void ResolveShortcut(string shortcutPath, out string target, out string arguments)
        {
            target = string.Empty;
            arguments = string.Empty;
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type == null) return;
                var shell = Activator.CreateInstance(type);
                if (shell == null) return;
                try
                {
                    var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                        new object[] { shortcutPath });
                    if (link == null) return;
                    try
                    {
                        target = Convert.ToString(link.GetType().InvokeMember("TargetPath",
                            BindingFlags.GetProperty, null, link, null));
                        arguments = Convert.ToString(link.GetType().InvokeMember("Arguments",
                            BindingFlags.GetProperty, null, link, null));
                    }
                    finally
                    {
                        try { System.Runtime.InteropServices.Marshal.ReleaseComObject(link); } catch { }
                    }
                }
                finally
                {
                    try { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); } catch { }
                }
            }
            catch
            {
                target = string.Empty;
                arguments = string.Empty;
            }
        }

        public static bool LooksLikeMsix(string command)
        {
            return !string.IsNullOrEmpty(command)
                && command.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string FirstGuid(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var match = System.Text.RegularExpressions.Regex.Match(text,
                @"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}");
            return match.Success ? match.Value : string.Empty;
        }
    }

    /// <summary>
    /// 启动项清单：HKCU/HKLM 的 Run/RunOnce、Wow6432Node Run、策略 Run、两个启动文件夹。
    /// 启用/禁用状态来自 Explorer\StartupApproved（byte[0] 偶数=启用，奇数=禁用），与任务管理器一致。
    /// </summary>
    public static class StartupInventory
    {
        private const string ApprovedRun = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string ApprovedRun32 = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
        private const string ApprovedFolder =
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

        private sealed class Source
        {
            public string Hive;
            public string KeyPath;
            public string SourceName;
            public bool IsRunOnce;
            public bool IsPolicy;
            public bool IsWow32;
        }

        public static List<StartupItem> Scan(bool verifySignatures = true)
        {
            var items = new List<StartupItem>();
            var sources = new[]
            {
                new Source { Hive = "HKCU", KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", SourceName = "当前用户 Run" },
                new Source { Hive = "HKCU", KeyPath = @"Software\Microsoft\Windows\CurrentVersion\RunOnce", SourceName = "当前用户 RunOnce", IsRunOnce = true },
                new Source { Hive = "HKLM", KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", SourceName = "所有用户 Run" },
                new Source { Hive = "HKLM", KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", SourceName = "所有用户 RunOnce", IsRunOnce = true },
                new Source { Hive = "HKLM", KeyPath = @"SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\Run", SourceName = "所有用户 Run（32 位）", IsWow32 = true },
                new Source { Hive = "HKLM", KeyPath = @"SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\RunOnce", SourceName = "所有用户 RunOnce（32 位）", IsRunOnce = true, IsWow32 = true },
                new Source { Hive = "HKCU", KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run", SourceName = "策略 Run", IsPolicy = true },
                new Source { Hive = "HKLM", KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run", SourceName = "策略 Run", IsPolicy = true }
            };

            foreach (var source in sources)
            {
                try
                {
                    using (var key = RegistryUtil.BaseKey(source.Hive).OpenSubKey(source.KeyPath))
                    {
                        if (key == null) continue;
                        foreach (var name in key.GetValueNames())
                        {
                            var command = Convert.ToString(key.GetValue(name)) ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(command)) continue;
                            var exe = CommandLineUtil.ResolveExecutable(command);
                            var item = new StartupItem
                            {
                                Id = source.Hive + "|" + source.KeyPath + "|" + name,
                                Name = name,
                                Command = command,
                                FilePath = exe,
                                Location = source.KeyPath,
                                Source = source.SourceName,
                                RegistryHive = source.Hive,
                                RegistryPath = source.KeyPath,
                                ValueName = name,
                                ApprovedValueName = name,
                                IsTask = false,
                                IsFolder = false,
                                IsRunOnce = source.IsRunOnce,
                                IsPolicy = source.IsPolicy,
                                Enabled = true
                            };
                            var approvedPath = source.IsRunOnce || source.IsPolicy
                                ? null
                                : source.IsWow32 ? ApprovedRun32 : ApprovedRun;
                            if (approvedPath != null)
                            {
                                var blob = RegistryUtil.ReadValue(source.Hive, approvedPath, name) as byte[];
                                if (blob != null && blob.Length > 0)
                                {
                                    item.Enabled = (blob[0] & 1) == 0;
                                }
                            }
                            ApplySignature(item, verifySignatures);
                            items.Add(item);
                        }
                    }
                }
                catch
                {
                }
            }

            ScanFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "HKCU",
                "当前用户启动文件夹", verifySignatures);
            ScanFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "HKLM",
                "所有用户启动文件夹", verifySignatures);

            return items.OrderByDescending(x => x.Enabled).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void ScanFolder(List<StartupItem> items, string folder, string hive, string source,
            bool verifySignatures)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            try
            {
                foreach (var file in Directory.GetFiles(folder))
                {
                    var ext = Path.GetExtension(file);
                    if (!string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var name = Path.GetFileNameWithoutExtension(file);
                    string target = file;
                    string arguments = string.Empty;
                    if (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        CommandLineUtil.ResolveShortcut(file, out target, out arguments);
                        if (string.IsNullOrEmpty(target)) target = file;
                    }
                    else if (string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var url = File.ReadAllLines(file)
                                .FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase));
                            if (!string.IsNullOrEmpty(url)) target = url.Substring(4);
                        }
                        catch
                        {
                        }
                    }

                    var item = new StartupItem
                    {
                        Id = "folder|" + file,
                        Name = name,
                        Command = string.IsNullOrEmpty(arguments) ? target : "\"" + target + "\" " + arguments,
                        FilePath = File.Exists(target) ? target : string.Empty,
                        Location = file,
                        Source = source,
                        RegistryHive = hive,
                        RegistryPath = ApprovedFolder,
                        ValueName = Path.GetFileName(file),
                        ApprovedValueName = Path.GetFileName(file),
                        IsFolder = true,
                        Enabled = true
                    };
                    var blob = RegistryUtil.ReadValue(hive, ApprovedFolder, Path.GetFileName(file)) as byte[];
                    if (blob != null && blob.Length > 0) item.Enabled = (blob[0] & 1) == 0;
                    ApplySignature(item, verifySignatures);
                    items.Add(item);
                }
            }
            catch
            {
            }
        }

        private static void ApplySignature(StartupItem item, bool verify)
        {
            if (!verify || string.IsNullOrEmpty(item.FilePath) || !File.Exists(item.FilePath)) return;
            var report = SignatureInspector.Inspect(item.FilePath, false);
            item.Signature = report.TrustText;
            item.SignatureDetail = report.Detail;
            if (string.IsNullOrWhiteSpace(item.Publisher)
                && !string.IsNullOrWhiteSpace(report.SignerName))
            {
                item.Publisher = report.SignerName;
            }
        }

        /// <summary>
        /// 通过 StartupApproved 启用或禁用启动项。RunOnce 与策略项不支持切换，会明确返回原因。
        /// </summary>
        public static bool SetEnabled(StartupItem item, bool enabled, out string error)
        {
            error = string.Empty;
            if (item == null) { error = "没有选择启动项。"; return false; }
            if (item.IsPolicy)
            {
                error = "策略启动项由组策略控制，这里不会去改它。";
                return false;
            }
            if (item.IsRunOnce)
            {
                error = "RunOnce 项会在下次启动时执行，Windows 不读取 StartupApproved，因此无法在这里禁用。";
                return false;
            }

            try
            {
                string approvedPath;
                if (item.IsFolder)
                {
                    approvedPath = ApprovedFolder;
                }
                else if (string.Equals(item.RegistryHive, "HKLM", StringComparison.OrdinalIgnoreCase)
                         && item.RegistryPath.IndexOf("Wow6432Node", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    approvedPath = ApprovedRun32;
                }
                else
                {
                    approvedPath = ApprovedRun;
                }

                using (var key = RegistryUtil.BaseKey(item.RegistryHive).CreateSubKey(approvedPath))
                {
                    if (key == null)
                    {
                        error = "没有权限写入 StartupApproved（需要管理员权限）。";
                        return false;
                    }
                    var valueName = string.IsNullOrEmpty(item.ApprovedValueName) ? item.ValueName : item.ApprovedValueName;
                    var blob = key.GetValue(valueName) as byte[];
                    if (blob == null || blob.Length < 12)
                    {
                        var padded = new byte[12];
                        if (blob != null) Array.Copy(blob, padded, Math.Min(blob.Length, 12));
                        blob = padded;
                    }
                    blob[0] = enabled ? (byte)2 : (byte)3;
                    if (!enabled)
                    {
                        var ft = BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc());
                        Array.Copy(ft, 0, blob, 4, 8);
                    }
                    key.SetValue(valueName, blob, RegistryValueKind.Binary);
                }
                item.Enabled = enabled;
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                error = "拒绝访问：禁用所有用户的启动项需要管理员权限。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// 服务清单与启停。Windows 服务元数据来自注册表，状态来自 ServiceController。
    /// </summary>
    public static class ServiceInventory
    {
        private static readonly HashSet<string> CriticalServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "Power", "PlugPlay", "BrokerInfrastructure",
            "SamSs", "Winmgmt", "EventLog", "Schedule", "Themes", "Audiosrv", "AudioEndpointBuilder",
            "CryptSvc", "Dnscache", "Dhcp", "NlaSvc", "netprofm", "LanmanWorkstation", "LanmanServer",
            "W32Time", "gpsvc", "ProfSvc", "UserManager", "StateRepository", "SystemEventsBroker",
            "TextInputManagementService", "CoreMessagingRegistrar", "BFE", "mpssvc", "WinDefend",
            "SecurityHealthService", "wuauserv", "TrustedInstaller", "msiserver", "Wcmsvc", "WlanSvc"
        };

        public static List<ServiceItem> Scan(bool verifySignatures = true)
        {
            var list = new List<ServiceItem>();
            var descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services"))
                {
                    if (key != null)
                    {
                        foreach (var name in key.GetSubKeyNames())
                        {
                            try
                            {
                                using (var sub = key.OpenSubKey(name))
                                {
                                    if (sub == null) continue;
                                    descriptions[name] = RegistryUtil.ResolveIndirectString(
                                        Convert.ToString(sub.GetValue("Description")) ?? string.Empty);
                                }
                            }
                            catch
                            {
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            ServiceController[] controllers;
            try
            {
                controllers = ServiceController.GetServices();
            }
            catch
            {
                return list;
            }

            foreach (var controller in controllers)
            {
                ServiceItem item;
                try
                {
                    var name = controller.ServiceName;
                    var imagePath = RegistryUtil.ReadString("HKLM",
                        @"SYSTEM\CurrentControlSet\Services\" + name, "ImagePath", string.Empty);
                    var start = RegistryUtil.ReadInt("HKLM",
                        @"SYSTEM\CurrentControlSet\Services\" + name, "Start", 3);
                    var delayed = RegistryUtil.ReadInt("HKLM",
                        @"SYSTEM\CurrentControlSet\Services\" + name, "DelayedAutostart", 0) == 1;
                    var exe = ResolveServiceExecutable(imagePath);
                    item = new ServiceItem
                    {
                        Name = name,
                        DisplayName = string.IsNullOrWhiteSpace(controller.DisplayName) ? name : controller.DisplayName,
                        Description = descriptions.ContainsKey(name) ? descriptions[name] : string.Empty,
                        Status = StatusText(controller.Status),
                        StartType = StartText(start),
                        DelayedAutoStart = delayed,
                        CanStop = SafeCanStop(controller),
                        IsMicrosoft = IsMicrosoftService(exe),
                        BinaryPath = imagePath,
                        IsCritical = CriticalServices.Contains(name)
                    };
                    if (verifySignatures && !string.IsNullOrEmpty(exe) && File.Exists(exe))
                    {
                        var report = SignatureInspector.Inspect(exe, false);
                        item.Signature = report.TrustText;
                        item.SignatureDetail = report.Detail;
                        if (!item.IsMicrosoft) item.IsMicrosoft = report.IsMicrosoft;
                    }
                    list.Add(item);
                }
                catch
                {
                }
                finally
                {
                    try { controller.Dispose(); } catch { }
                }
            }
            return list.OrderByDescending(s => s.IsCritical).ThenBy(s => s.DisplayName,
                StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string ResolveServiceExecutable(string imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath)) return string.Empty;
            var exe = CommandLineUtil.ResolveExecutable(imagePath);
            if (string.IsNullOrEmpty(exe)) return string.Empty;
            if (exe.IndexOf('\\') < 0)
            {
                exe = Path.Combine(Environment.SystemDirectory, exe);
            }
            return exe;
        }

        private static bool IsMicrosoftService(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return false;
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return exe.StartsWith(windows, StringComparison.OrdinalIgnoreCase);
        }

        private static bool SafeCanStop(ServiceController controller)
        {
            try { return controller.CanStop; } catch { return false; }
        }

        public static string StatusText(ServiceControllerStatus status)
        {
            switch (status)
            {
                case ServiceControllerStatus.Running: return "运行中";
                case ServiceControllerStatus.Stopped: return "已停止";
                case ServiceControllerStatus.StartPending: return "正在启动";
                case ServiceControllerStatus.StopPending: return "正在停止";
                case ServiceControllerStatus.Paused: return "已暂停";
                case ServiceControllerStatus.PausePending: return "正在暂停";
                case ServiceControllerStatus.ContinuePending: return "正在恢复";
                default: return status.ToString();
            }
        }

        private static string StartText(int start)
        {
            switch (start)
            {
                case 0: return "引导";
                case 1: return "系统";
                case 2: return "自动";
                case 3: return "手动";
                case 4: return "已禁用";
                default: return "未知";
            }
        }

        /// <summary>设置启动类型：auto / delayed-auto / demand / disabled。</summary>
        public static bool SetStartType(string serviceName, string mode, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(serviceName)) { error = "服务名为空。"; return false; }
            if (string.Equals(mode, "disabled", StringComparison.OrdinalIgnoreCase)
                && CriticalServices.Contains(serviceName))
            {
                error = "这是系统关键服务，不允许在这里禁用。";
                return false;
            }
            var result = ShellRunner.Run(Path.Combine(Environment.SystemDirectory, "sc.exe"),
                "config \"" + serviceName + "\" start= " + mode, 20000);
            if (!result.Success)
            {
                error = result.Text;
                return false;
            }
            return true;
        }

        public static bool StartService(string serviceName, out string error)
        {
            error = string.Empty;
            try
            {
                using (var controller = new ServiceController(serviceName))
                {
                    controller.Start();
                    controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool StopService(string serviceName, out string error)
        {
            error = string.Empty;
            if (CriticalServices.Contains(serviceName))
            {
                error = "这是系统关键服务，停止它可能导致系统不稳定，已拒绝。";
                return false;
            }
            try
            {
                using (var controller = new ServiceController(serviceName))
                {
                    if (!controller.CanStop)
                    {
                        error = "该服务报告无法停止。";
                        return false;
                    }
                    controller.Stop();
                    controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// 进程清单。结束进程前必须通过 ProcessGuard（tac/qoder/XLSmart/天禧等一律拒绝）。
    /// </summary>
    public static class ProcessInventory
    {
        public static List<ProcessItem> Scan(bool includeSignatures = false)
        {
            var list = new List<ProcessItem>();
            Process[] processes;
            try { processes = Process.GetProcesses(); }
            catch { return list; }

            foreach (var process in processes)
            {
                try
                {
                    var name = process.ProcessName;
                    var item = new ProcessItem
                    {
                        Id = process.Id,
                        Name = name,
                        MemoryBytes = SafeMemory(process),
                        Description = string.Empty,
                        Company = string.Empty,
                        Signature = string.Empty,
                        SignatureDetail = string.Empty
                    };
                    item.MemoryText = SystemManagerFormat.Bytes(item.MemoryBytes);
                    try { item.StartTime = process.StartTime; } catch { }
                    try
                    {
                        var path = process.MainModule != null ? process.MainModule.FileName : string.Empty;
                        item.Path = path;
                        if (!string.IsNullOrEmpty(path))
                        {
                            try
                            {
                                var info = FileVersionInfo.GetVersionInfo(path);
                                item.Description = info.FileDescription ?? string.Empty;
                                item.Company = info.CompanyName ?? string.Empty;
                            }
                            catch
                            {
                            }
                            if (includeSignatures && File.Exists(path))
                            {
                                var report = SignatureInspector.Inspect(path, false);
                                item.Signature = report.TrustText;
                                item.SignatureDetail = report.Detail;
                            }
                        }
                    }
                    catch
                    {
                    }

                    string reason;
                    item.IsProtected = ProcessGuard.IsProtected(name, process.Id, out reason);
                    item.ProtectedReason = reason;
                    list.Add(item);
                }
                catch
                {
                }
                finally
                {
                    try { process.Dispose(); } catch { }
                }
            }
            return list.OrderByDescending(p => p.MemoryBytes).ToList();
        }

        private static long SafeMemory(Process process)
        {
            try { return process.WorkingSet64; } catch { return 0; }
        }

        public static bool EndProcess(int pid, out string error)
        {
            error = string.Empty;
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    string reason;
                    if (ProcessGuard.IsProtected(process.ProcessName, process.Id, out reason))
                    {
                        error = reason;
                        return false;
                    }
                    if (ProcessGuard.IsElevationCritical(process.ProcessName))
                    {
                        error = "这是登录/桌面关键进程，结束它会让当前会话不可用。";
                        return false;
                    }
                    process.Kill();
                    return true;
                }
            }
            catch (ArgumentException)
            {
                error = "进程已经退出。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
