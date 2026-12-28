using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace SmartSqlTools.SystemManager
{
    /// <summary>系统/应用程序错误日志（最近 N 条警告与错误）。</summary>
    public static class EventLogInventory
    {
        public static List<EventLogItem> Scan(int maxEvents, out string error)
        {
            error = string.Empty;
            maxEvents = Math.Max(10, Math.Min(1000, maxEvents));
            var script = "$events=@(Get-WinEvent -FilterHashtable @{"
                + "LogName=@('System','Application');Level=1,2,3} -MaxEvents " + maxEvents
                + " -ErrorAction Stop);"
                + "$out=foreach ($e in $events) { [PSCustomObject]@{ "
                + "TimeCreated=$e.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss'); "
                + "Level=[string]$e.LevelDisplayName; Provider=[string]$e.ProviderName; "
                + "Id=[int]$e.Id; LogName=[string]$e.LogName; Message=[string]$e.Message } };"
                + "$out | ConvertTo-Json -Compress -Depth 3";
            var result = ShellRunner.PowerShell(script, null, 180000);
            if (!result.Success)
            {
                error = result.Text;
                return new List<EventLogItem>();
            }
            var list = ShellRunner.ParseJsonList<EventLogItem>(result.StandardOutput);
            foreach (var item in list)
            {
                if (item.Message != null && item.Message.Length > 500)
                {
                    item.Message = item.Message.Substring(0, 500) + "…";
                }
            }
            return list;
        }
    }

    /// <summary>系统/用户环境变量。Path 等关键变量禁止删除，但允许编辑。</summary>
    public static class EnvironmentVariableInventory
    {
        private static readonly HashSet<string> CriticalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Path", "windir", "SystemRoot", "SystemDrive", "TEMP", "TMP", "USERPROFILE",
            "ProgramFiles", "ProgramFiles(x86)", "ProgramData", "ComSpec", "OS"
        };

        public static List<EnvVariable> Scan()
        {
            var list = new List<EnvVariable>();
            Add(list, EnvironmentVariableTarget.Machine, "系统");
            Add(list, EnvironmentVariableTarget.User, "当前用户");
            return list.OrderBy(v => v.Scope == "系统" ? 0 : 1)
                .ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void Add(List<EnvVariable> list, EnvironmentVariableTarget target, string scope)
        {
            try
            {
                var variables = Environment.GetEnvironmentVariables(target);
                foreach (DictionaryEntry entry in variables)
                {
                    var name = Convert.ToString(entry.Key);
                    var value = Convert.ToString(entry.Value);
                    list.Add(new EnvVariable
                    {
                        Scope = scope,
                        Name = name,
                        Value = value,
                        Kind = scope,
                        IsExpandable = value != null && value.IndexOf('%') >= 0
                    });
                }
            }
            catch
            {
            }
        }

        public static bool Set(string scope, string name, string value, out string error)
        {
            error = string.Empty;
            var cleanName = (name ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(cleanName) || cleanName.IndexOf('=') >= 0)
            {
                error = "变量名不能为空，也不能包含 =。";
                return false;
            }
            if (string.IsNullOrEmpty(value) && CriticalNames.Contains(cleanName))
            {
                error = "这是系统关键变量，不能清空。";
                return false;
            }
            var target = scope == "系统" ? EnvironmentVariableTarget.Machine : EnvironmentVariableTarget.User;
            try
            {
                Environment.SetEnvironmentVariable(cleanName, value, target);
                var actual = Environment.GetEnvironmentVariable(cleanName, target);
                if (!string.Equals(actual ?? string.Empty, value ?? string.Empty, StringComparison.Ordinal))
                {
                    error = "写入没有生效" + (target == EnvironmentVariableTarget.Machine
                        ? "（需要管理员权限）。" : "。");
                    return false;
                }
                RegistryUtil.BroadcastSettingChange();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool Delete(string scope, string name, out string error)
        {
            error = string.Empty;
            var cleanName = (name ?? string.Empty).Trim();
            if (CriticalNames.Contains(cleanName))
            {
                error = "这是系统关键变量，不允许删除。";
                return false;
            }
            var target = scope == "系统" ? EnvironmentVariableTarget.Machine : EnvironmentVariableTarget.User;
            try
            {
                Environment.SetEnvironmentVariable(cleanName, null, target);
                if (Environment.GetEnvironmentVariable(cleanName, target) != null)
                {
                    error = "删除没有生效" + (target == EnvironmentVariableTarget.Machine
                        ? "（需要管理员权限）。" : "。");
                    return false;
                }
                RegistryUtil.BroadcastSettingChange();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>性能与电源：待机内存清理、计时器分辨率、电源计划。</summary>
    public static class PerformanceTools
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LuidAndAttributes
        {
            public Luid Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenPrivileges
        {
            public uint PrivilegeCount;
            public LuidAndAttributes Privilege;
        }

        private const uint TokenAdjustPrivileges = 0x0020;
        private const uint TokenQuery = 0x0008;
        private const uint SePrivilegeEnabled = 0x0002;
        private const int SystemMemoryListInformation = 80;
        private const int MemoryPurgeStandbyList = 4;

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string system, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll,
            ref TokenPrivileges newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("ntdll.dll")]
        private static extern int NtSetSystemInformation(int infoClass, ref int info, int length);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryTimerResolution(out uint minimum, out uint maximum, out uint current);

        public static bool PurgeStandby(out string error)
        {
            error = string.Empty;
            if (!IntegrityService.IsAdministrator())
            {
                error = "清理待机内存需要管理员权限。";
                return false;
            }
            try
            {
                EnablePrivilege();
                var command = MemoryPurgeStandbyList;
                var status = NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int));
                if (status != 0)
                {
                    error = "系统拒绝清理待机内存（NTSTATUS 0x" + status.ToString("X8") + "）。";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void EnablePrivilege()
        {
            var token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out token))
                {
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }
                Luid luid;
                if (!LookupPrivilegeValue(null, "SeProfileSingleProcessPrivilege", out luid))
                {
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }
                var privileges = new TokenPrivileges
                {
                    PrivilegeCount = 1,
                    Privilege = new LuidAndAttributes { Luid = luid, Attributes = SePrivilegeEnabled }
                };
                if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
                {
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }
                var last = Marshal.GetLastWin32Error();
                if (last == 1300)
                {
                    throw new UnauthorizedAccessException("当前账户没有 SeProfileSingleProcessPrivilege 权限。");
                }
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        public static long ReadStandbyBytes()
        {
            try
            {
                var row = Wmi.First("SELECT StandbyCacheNormalPriorityBytes,StandbyCacheReserveBytes,"
                    + "StandbyCacheCoreBytes FROM Win32_PerfRawData_PerfOS_Memory");
                if (row != null)
                {
                    var total = Wmi.Long(row, "StandbyCacheNormalPriorityBytes")
                        + Wmi.Long(row, "StandbyCacheReserveBytes")
                        + Wmi.Long(row, "StandbyCacheCoreBytes");
                    if (total > 0) return total;
                }
            }
            catch
            {
            }
            return 0;
        }

        public static double ReadTimerResolutionMs()
        {
            try
            {
                uint minimum, maximum, current;
                if (NtQueryTimerResolution(out minimum, out maximum, out current) == 0)
                {
                    return current / 10000.0;
                }
            }
            catch
            {
            }
            return 0;
        }

        public static PerformanceSnapshot GetSnapshot()
        {
            var snapshot = new PerformanceSnapshot
            {
                StandbyBytes = ReadStandbyBytes(),
                TimerResolutionMs = ReadTimerResolutionMs(),
                PowerPlan = GetActivePowerPlanName(),
                ProcessorCount = Environment.ProcessorCount
            };
            snapshot.StandbyText = SystemManagerFormat.Bytes(snapshot.StandbyBytes);
            snapshot.TimerText = snapshot.TimerResolutionMs > 0
                ? snapshot.TimerResolutionMs.ToString("0.0##") + " ms"
                : "未知";
            try
            {
                snapshot.AffinityMask = "0x" + Process.GetCurrentProcess().ProcessorAffinity.ToInt64().ToString("X");
            }
            catch
            {
                snapshot.AffinityMask = "未知";
            }
            return snapshot;
        }

        public static List<PowerPlanItem> ListPowerPlans()
        {
            var list = new List<PowerPlanItem>();
            var result = ShellRunner.Run(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/list",
                20000);
            var regex = new Regex(
                @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\(([^)]*)\)",
                RegexOptions.Compiled);
            if (result.Success)
            {
                foreach (var line in (result.StandardOutput ?? string.Empty)
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var match = regex.Match(line);
                    if (!match.Success) continue;
                    list.Add(new PowerPlanItem
                    {
                        Guid = match.Groups[1].Value,
                        Name = match.Groups[2].Value.Trim(),
                        IsActive = line.TrimEnd().EndsWith("*", StringComparison.Ordinal)
                    });
                }
            }
            if (list.Count == 0)
            {
                list.Add(new PowerPlanItem
                {
                    Guid = "381b4222-f694-41f0-9685-ff5bb260df2e", Name = "平衡", IsActive = true
                });
                list.Add(new PowerPlanItem
                {
                    Guid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", Name = "高性能"
                });
                list.Add(new PowerPlanItem
                {
                    Guid = "a1841308-3541-4fab-bc81-f71556f20b4a", Name = "节能"
                });
            }
            return list;
        }

        public static string GetActivePowerPlanName()
        {
            var plans = ListPowerPlans();
            var active = plans.FirstOrDefault(p => p.IsActive);
            return active == null ? "未知" : active.Name;
        }

        public static bool SetPowerPlan(string guid, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(guid) || CommandLineUtil.FirstGuid(guid).Length == 0)
            {
                error = "无效的电源计划 GUID。";
                return false;
            }
            var result = ShellRunner.Run(Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                "/setactive " + CommandLineUtil.FirstGuid(guid), 20000);
            if (!result.Success)
            {
                error = result.Text;
                return false;
            }
            return true;
        }
    }

    /// <summary>游戏相关开关（Game Mode / Game DVR / GPU 调度 / 网络节流 / 系统响应）。</summary>
    public static class GamingTools
    {
        private const string GraphicsDrivers =
            @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
        private const string MultimediaProfile =
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";

        public static List<GamingTweak> Scan()
        {
            var list = new List<GamingTweak>
            {
                new GamingTweak
                {
                    Id = "game-mode",
                    Name = "Game Mode 游戏模式",
                    Description = "让 Windows 优先把 CPU/GPU 资源给前台游戏。",
                    Enabled = RegistryUtil.ReadInt("HKCU", @"Software\Microsoft\GameBar",
                        "AutoGameModeEnabled", 1) != 0
                },
                new GamingTweak
                {
                    Id = "game-dvr",
                    Name = "关闭 Game DVR 录制",
                    Description = "关闭后台录制，减少游戏时的编码开销。",
                    Enabled = RegistryUtil.ReadInt("HKCU", @"System\GameConfigStore",
                        "GameDVR_Enabled", 1) == 0
                },
                new GamingTweak
                {
                    Id = "hw-gpu",
                    Name = "硬件 GPU 调度",
                    Description = "开启 HwSchMode（需要重启显卡驱动/系统）。",
                    NeedsAdmin = true,
                    NeedsReboot = true,
                    Enabled = RegistryUtil.ReadInt("HKLM", GraphicsDrivers, "HwSchMode", 1) == 2
                },
                new GamingTweak
                {
                    Id = "network-throttle",
                    Name = "关闭网络节流",
                    Description = "把 NetworkThrottlingIndex 设为不限制，降低多人游戏延迟抖动。",
                    NeedsAdmin = true,
                    Enabled = RegistryUtil.ReadInt("HKLM", MultimediaProfile,
                        "NetworkThrottlingIndex", 10) == -1
                },
                new GamingTweak
                {
                    Id = "responsiveness",
                    Name = "提高系统响应",
                    Description = "把 SystemResponsiveness 调到 10，优先响应用户输入与游戏。",
                    NeedsAdmin = true,
                    Enabled = RegistryUtil.ReadInt("HKLM", MultimediaProfile,
                        "SystemResponsiveness", 20) <= 10
                }
            };
            return list;
        }

        public static bool Set(GamingTweak tweak, bool enabled, out string error)
        {
            error = string.Empty;
            if (tweak == null) { error = "没有选择项目。"; return false; }
            switch (tweak.Id)
            {
                case "game-mode":
                    return Write("HKCU", @"Software\Microsoft\GameBar", "AutoGameModeEnabled",
                        enabled ? 1 : 0, out error);
                case "game-dvr":
                    if (!Write("HKCU", @"System\GameConfigStore", "GameDVR_Enabled", enabled ? 0 : 1,
                        out error)) return false;
                    return Write("HKCU", @"Software\Microsoft\Windows\CurrentVersion\GameDVR",
                        "AppCaptureEnabled", enabled ? 0 : 1, out error);
                case "hw-gpu":
                    return Write("HKLM", GraphicsDrivers, "HwSchMode", enabled ? 2 : 1, out error);
                case "network-throttle":
                    return Write("HKLM", MultimediaProfile, "NetworkThrottlingIndex",
                        enabled ? unchecked((int)0xFFFFFFFF) : 10, out error);
                case "responsiveness":
                    return Write("HKLM", MultimediaProfile, "SystemResponsiveness", enabled ? 10 : 20,
                        out error);
                default:
                    error = "未知项目。";
                    return false;
            }
        }

        private static bool Write(string hive, string path, string name, int value, out string error)
        {
            error = string.Empty;
            if (!RegistryUtil.WriteValue(hive, path, name, value, RegistryValueKind.DWord))
            {
                error = "写入注册表失败" + (hive == "HKLM" ? "（需要管理员权限）。" : "。");
                return false;
            }
            return true;
        }
    }

    /// <summary>浅色/深色主题（并广播 ImmersiveColorSet，让资源管理器及时换色）。</summary>
    public static class ThemeTools
    {
        private const string Personalize =
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam,
            uint flags, uint timeout, out IntPtr result);

        public static bool IsDarkMode()
        {
            return RegistryUtil.ReadInt("HKCU", Personalize, "AppsUseLightTheme", 1) == 0;
        }

        public static bool SetDarkMode(bool dark)
        {
            var ok = RegistryUtil.WriteValue("HKCU", Personalize, "AppsUseLightTheme", dark ? 0 : 1,
                RegistryValueKind.DWord);
            ok &= RegistryUtil.WriteValue("HKCU", Personalize, "SystemUsesLightTheme", dark ? 0 : 1,
                RegistryValueKind.DWord);
            try
            {
                IntPtr result;
                SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "ImmersiveColorSet",
                    0x0002, 3000, out result);
            }
            catch
            {
            }
            return ok;
        }
    }

    /// <summary>系统修复动作：SFC/DISM 检查、Windows 功能入口、启动性能事件。</summary>
    public static class RepairTools
    {
        public static ShellResult SfcVerify(CancellationToken token)
        {
            return ShellRunner.Run(Path.Combine(Environment.SystemDirectory, "sfc.exe"), "/verifyonly",
                900000, null, token);
        }

        public static ShellResult DismCheckHealth(CancellationToken token)
        {
            return ShellRunner.Run(Path.Combine(Environment.SystemDirectory, "Dism.exe"),
                "/Online /Cleanup-Image /CheckHealth", 300000, null, token);
        }

        public static ShellResult DismScanHealth(CancellationToken token)
        {
            return ShellRunner.Run(Path.Combine(Environment.SystemDirectory, "Dism.exe"),
                "/Online /Cleanup-Image /ScanHealth", 1800000, null, token);
        }

        public static bool OpenWindowsFeatures(out string error)
        {
            error = string.Empty;
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "optionalfeatures.exe"),
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool OpenSettingsPage(string page, out string error)
        {
            error = string.Empty;
            try
            {
                Process.Start(new ProcessStartInfo { FileName = "ms-settings:" + page, UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool EmptyRecycleBin(out string error)
        {
            var result = Tools3000.Cleanup.CleanupNative.EmptyRecycleBin(out error);
            return result;
        }

        public static List<BootEventItem> ReadBootEvents(int maxEvents)
        {
            maxEvents = Math.Max(1, Math.Min(100, maxEvents));
            var script = "$events=@(Get-WinEvent -FilterHashtable @{"
                + "LogName='Microsoft-Windows-Diagnostics-Performance/Operational';Id=100} -MaxEvents "
                + maxEvents + " -ErrorAction SilentlyContinue);"
                + "$out=foreach ($e in $events) { $boot=0;"
                + "try { $boot=[long]$e.Properties[0].Value } catch {};"
                + "[PSCustomObject]@{ TimeText=$e.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss'); "
                + "BootMs=$boot; Detail=[string]$e.Message } };"
                + "$out | ConvertTo-Json -Compress -Depth 3";
            var result = ShellRunner.PowerShell(script, null, 120000);
            if (!result.Success) return new List<BootEventItem>();
            var list = ShellRunner.ParseJsonList<BootEventItem>(result.StandardOutput);
            foreach (var item in list)
            {
                if (item.Detail != null && item.Detail.Length > 300)
                {
                    item.Detail = item.Detail.Substring(0, 300) + "…";
                }
            }
            return list;
        }

        public static List<WindowsFeatureItem> ListWindowsFeatures(out string error)
        {
            error = string.Empty;
            var script = "$items=@(Get-WindowsOptionalFeature -Online | Select-Object "
                + "FeatureName,@{N='State';E={[string]$_.State}});"
                + "$items | ConvertTo-Json -Compress -Depth 3";
            var result = ShellRunner.PowerShell(script, null, 300000);
            if (!result.Success)
            {
                error = result.Text;
                return new List<WindowsFeatureItem>();
            }
            return ShellRunner.ParseJsonList<WindowsFeatureItem>(result.StandardOutput)
                .OrderBy(f => f.FeatureName, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>生成系统报告（文本/HTML），不调用需要管理员或联网的接口。</summary>
    public static class SystemReportService
    {
        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        public static string GetDefaultReportPath()
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop))
            {
                desktop = Environment.CurrentDirectory;
            }
            return Path.Combine(desktop, "SmartSqlTools-系统报告-"
                + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".html");
        }

        public static bool SaveReport(string path, bool html, out string error)
        {
            error = string.Empty;
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, html ? BuildHtmlReport() : BuildTextReport(), new UTF8Encoding(true));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static string BuildTextReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine("SmartSqlTools · Windows 系统报告");
            sb.AppendLine("生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("计算机：" + Environment.MachineName + " · 用户：" + Environment.UserName);
            sb.AppendLine("管理员：" + (IntegrityService.IsAdministrator() ? "是" : "否"));
            sb.AppendLine();

            var os = Wmi.First("SELECT Caption,Version,BuildNumber,OSArchitecture,LastBootUpTime "
                + "FROM Win32_OperatingSystem");
            sb.AppendLine("【操作系统】");
            sb.AppendLine("  " + Wmi.Str(os, "Caption") + " · " + Wmi.Str(os, "OSArchitecture"));
            sb.AppendLine("  版本 " + Wmi.Str(os, "Version") + " · Build " + Wmi.Str(os, "BuildNumber"));
            var boot = Wmi.Date(os, "LastBootUpTime");
            if (boot.HasValue)
            {
                sb.AppendLine("  上次启动 " + boot.Value.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            try
            {
                sb.AppendLine("  已运行 " + SystemManagerFormat.Duration(
                    TimeSpan.FromMilliseconds(GetTickCount64())));
            }
            catch
            {
            }
            sb.AppendLine();

            var cpu = Wmi.First("SELECT Name,NumberOfCores,NumberOfLogicalProcessors FROM Win32_Processor");
            sb.AppendLine("【处理器】");
            sb.AppendLine("  " + Wmi.Str(cpu, "Name").Trim());
            sb.AppendLine("  核心 " + Wmi.Int(cpu, "NumberOfCores") + " / 线程 "
                + Wmi.Int(cpu, "NumberOfLogicalProcessors"));
            sb.AppendLine();

            sb.AppendLine("【内存】");
            try
            {
                var memory = Wmi.First("SELECT TotalPhysicalMemory,FreePhysicalMemory FROM Win32_OperatingSystem");
                var total = Wmi.Long(memory, "TotalPhysicalMemory");
                var free = Wmi.Long(memory, "FreePhysicalMemory") * 1024L;
                sb.AppendLine("  总计 " + SystemManagerFormat.Bytes(total) + " · 可用 "
                    + SystemManagerFormat.Bytes(free));
            }
            catch
            {
                sb.AppendLine("  读取失败");
            }
            sb.AppendLine();

            sb.AppendLine("【磁盘】");
            foreach (var drive in SafeDrives())
            {
                sb.AppendLine("  " + drive.Name + " " + SystemManagerFormat.Bytes(drive.FreeBytes) + " 可用 / "
                    + SystemManagerFormat.Bytes(drive.TotalBytes) + "（" + drive.UsageText + "）");
            }
            sb.AppendLine();

            var signature = SignatureInspector.Inspect(CurrentExePath(), false);
            sb.AppendLine("【本程序签名】");
            sb.AppendLine("  " + signature.TrustText + " · " + signature.PublisherText);
            sb.AppendLine("  SHA-256：" + (string.IsNullOrEmpty(signature.Sha256)
                ? IntegrityService.HashFile(signature.Path) : signature.Sha256));
            sb.AppendLine();

            sb.AppendLine("【数量统计】");
            try { sb.AppendLine("  启动项 " + StartupInventory.Scan(false).Count); }
            catch { }
            try
            {
                sb.AppendLine("  服务 " + System.ServiceProcess.ServiceController.GetServices().Length);
            }
            catch
            {
            }
            try { sb.AppendLine("  进程 " + Process.GetProcesses().Length); }
            catch { }
            sb.AppendLine();

            var battery = SystemHealthService.ReadBattery();
            if (battery != null && battery.Present)
            {
                sb.AppendLine("【电池】");
                sb.AppendLine("  电量 " + battery.ChargePercent + "% · " + battery.Status);
                sb.AppendLine("  设计容量 " + battery.DesignCapacityMwh + " mWh · 满充容量 "
                    + battery.FullChargeCapacityMwh + " mWh");
                sb.AppendLine("  损耗 " + battery.WearPercent.ToString("0.0") + "% · " + battery.HealthText);
                sb.AppendLine();
            }

            sb.AppendLine("报告由 SmartSqlTools 生成，仅包含本机只读信息。");
            return sb.ToString();
        }

        private static List<DiskInfoModel> SafeDrives()
        {
            var list = new List<DiskInfoModel>();
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    var total = drive.TotalSize;
                    var free = drive.TotalFreeSpace;
                    list.Add(new DiskInfoModel
                    {
                        Name = drive.Name.TrimEnd('\\'),
                        Label = drive.VolumeLabel,
                        FileSystem = drive.DriveFormat,
                        TotalBytes = total,
                        FreeBytes = free,
                        UsedPercent = total <= 0 ? 0 : (total - free) * 100.0 / total,
                        TotalText = SystemManagerFormat.Bytes(total),
                        FreeText = SystemManagerFormat.Bytes(free)
                    });
                }
            }
            catch
            {
            }
            return list;
        }

        private static string CurrentExePath()
        {
            try
            {
                return Process.GetCurrentProcess().MainModule != null
                    ? Process.GetCurrentProcess().MainModule.FileName
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SmartSqlTools.exe");
            }
            catch
            {
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SmartSqlTools.exe");
            }
        }

        public static string BuildHtmlReport()
        {
            var text = BuildTextReport();
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
            sb.AppendLine("<title>SmartSqlTools 系统报告</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Microsoft YaHei',Segoe UI,sans-serif;background:#f5f7fa;color:#1f2937;margin:0;padding:32px;}");
            sb.AppendLine(".card{max-width:900px;margin:0 auto;background:#fff;border-radius:14px;box-shadow:0 10px 30px rgba(15,23,42,.08);padding:32px;}");
            sb.AppendLine("h1{font-size:22px;margin:0 0 4px;}p.sub{color:#6b7280;margin:0 0 20px;font-size:13px;}");
            sb.AppendLine("pre{white-space:pre-wrap;word-break:break-word;font-family:Consolas,'Microsoft YaHei',monospace;font-size:13px;line-height:1.7;background:#f8fafc;border:1px solid #e5e7eb;border-radius:10px;padding:18px;}");
            sb.AppendLine("footer{margin-top:18px;font-size:12px;color:#9ca3af;text-align:center;}");
            sb.AppendLine("</style></head><body><div class=\"card\">");
            sb.AppendLine("<h1>SmartSqlTools · Windows 系统报告</h1>");
            sb.AppendLine("<p class=\"sub\">由本机只读信息生成，可安全分享。请留意其中包含计算机名与用户名。</p>");
            sb.Append("<pre>").Append(Html(text)).AppendLine("</pre>");
            sb.AppendLine("<footer>SmartSqlTools System Manager</footer>");
            sb.AppendLine("</div></body></html>");
            return sb.ToString();
        }

        private static string Html(string text)
        {
            return (text ?? string.Empty)
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;");
        }
    }
}
