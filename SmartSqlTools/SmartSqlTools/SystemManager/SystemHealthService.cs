using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Win32;
using SmartSqlTools.Tools3000.Cleanup;

namespace SmartSqlTools.SystemManager
{
    /// <summary>
    /// 系统体检：CPU / 内存 / 磁盘 / 电池 / 启动项 / Defender / 待重启 / 签名。
    /// 参考 SystemManager 的 Dashboard + HealthScore，但只使用 Windows 原生接口，
    /// 不引入需要签名内核驱动的 LibreHardwareMonitor。
    /// </summary>
    public static class SystemHealthService
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        public static HealthSnapshot Scan(CancellationToken token = default(CancellationToken))
        {
            var snapshot = new HealthSnapshot
            {
                ScannedAt = DateTime.Now,
                HostName = Environment.MachineName,
                IsAdministrator = IntegrityService.IsAdministrator()
            };

            token.ThrowIfCancellationRequested();
            FillOs(snapshot);
            FillCpu(snapshot);
            FillMemory(snapshot);
            FillDisks(snapshot);
            FillUptime(snapshot);
            FillDefender(snapshot);
            FillStartupAndCounts(snapshot);
            FillTempAndRecycle(snapshot);
            snapshot.PendingReboot = IsPendingReboot();
            snapshot.Signature = SignatureInspector.Inspect(snapshot.ExecutablePath());
            snapshot.SignatureText = snapshot.Signature == null
                ? "未知"
                : snapshot.Signature.TrustText + " · " + snapshot.Signature.PublisherText;
            snapshot.Battery = ReadBattery();

            BuildIssues(snapshot);
            snapshot.Score = ComputeScore(snapshot);
            snapshot.ScoreText = snapshot.Score >= 90 ? "优秀"
                : snapshot.Score >= 75 ? "良好"
                : snapshot.Score >= 60 ? "一般"
                : "需要处理";
            return snapshot;
        }

        public static Task<HealthSnapshot> ScanAsync(CancellationToken token = default(CancellationToken))
        {
            return Task.Run(() => Scan(token), token);
        }

        private static string ExecutablePath(this HealthSnapshot snapshot)
        {
            try
            {
                return Process.GetCurrentProcess().MainModule.FileName;
            }
            catch
            {
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SmartSqlTools.exe");
            }
        }

        private static void FillOs(HealthSnapshot snapshot)
        {
            var name = RegistryUtil.ReadString("HKLM",
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName", "Windows");
            var build = RegistryUtil.ReadString("HKLM",
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild", "0");
            var display = RegistryUtil.ReadString("HKLM",
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion", "");
            var ubr = RegistryUtil.ReadInt("HKLM",
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", 0);
            int buildNumber;
            if (int.TryParse(build, out buildNumber) && buildNumber >= 22000
                && name.IndexOf("Windows 10", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                name = name.Replace("Windows 10", "Windows 11");
            }
            snapshot.OsName = name + (string.IsNullOrEmpty(display) ? "" : " " + display)
                + " · Build " + build + (ubr > 0 ? "." + ubr : "");
        }

        private static void FillCpu(HealthSnapshot snapshot)
        {
            var row = Wmi.First("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            snapshot.CpuName = Wmi.Str(row, "Name").Trim();
            if (string.IsNullOrEmpty(snapshot.CpuName)) snapshot.CpuName = "未知处理器";
            double load = 0;
            try
            {
                using (var counter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true))
                {
                    counter.NextValue();
                    Thread.Sleep(250);
                    load = counter.NextValue();
                }
            }
            catch
            {
                try
                {
                    var loadRow = Wmi.First("SELECT LoadPercentage FROM Win32_Processor");
                    load = Wmi.Int(loadRow, "LoadPercentage");
                }
                catch
                {
                    load = 0;
                }
            }
            snapshot.CpuLoad = Math.Max(0, Math.Min(100, load));
            snapshot.CpuText = string.Format("{0:0.0}%", snapshot.CpuLoad);
        }

        private static void FillMemory(HealthSnapshot snapshot)
        {
            try
            {
                var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)) };
                if (GlobalMemoryStatusEx(ref status))
                {
                    var used = status.ullTotalPhys - status.ullAvailPhys;
                    snapshot.MemoryUsedPercent = status.ullTotalPhys == 0
                        ? 0
                        : used * 100.0 / status.ullTotalPhys;
                    snapshot.MemoryText = string.Format("{0} / {1}（{2:0.0}%）",
                        SystemManagerFormat.Bytes((long)used),
                        SystemManagerFormat.Bytes((long)status.ullTotalPhys),
                        snapshot.MemoryUsedPercent);
                    return;
                }
            }
            catch
            {
            }
            snapshot.MemoryUsedPercent = 0;
            snapshot.MemoryText = "无法读取";
        }

        private static void FillDisks(HealthSnapshot snapshot)
        {
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    var total = drive.TotalSize;
                    var free = drive.TotalFreeSpace;
                    var used = total <= 0 ? 0 : (total - free) * 100.0 / total;
                    snapshot.Disks.Add(new DiskInfoModel
                    {
                        Name = drive.Name.TrimEnd('\\'),
                        Label = string.IsNullOrEmpty(drive.VolumeLabel) ? "" : drive.VolumeLabel,
                        FileSystem = drive.DriveFormat,
                        TotalBytes = total,
                        FreeBytes = free,
                        UsedPercent = used,
                        TotalText = SystemManagerFormat.Bytes(total),
                        FreeText = SystemManagerFormat.Bytes(free)
                    });
                }
            }
            catch
            {
            }
        }

        private static void FillUptime(HealthSnapshot snapshot)
        {
            try
            {
                var ticks = GetTickCount64();
                snapshot.Uptime = TimeSpan.FromMilliseconds(ticks);
            }
            catch
            {
                snapshot.Uptime = TimeSpan.FromMilliseconds(Environment.TickCount & int.MaxValue);
            }
            snapshot.UptimeText = SystemManagerFormat.Duration(snapshot.Uptime);
        }

        private static void FillDefender(HealthSnapshot snapshot)
        {
            snapshot.DefenderEnabled = false;
            snapshot.DefenderText = "未知";
            try
            {
                var script = "Get-MpComputerStatus | Select-Object AMServiceEnabled,AntivirusEnabled,"
                    + "RealTimeProtectionEnabled,AntispywareEnabled | ConvertTo-Json -Compress";
                var result = ShellRunner.PowerShell(script, null, 8000);
                var row = ShellRunner.ParseJsonObject<Dictionary<string, object>>(result.StandardOutput);
                if (row != null)
                {
                    snapshot.DefenderEnabled = Bool(row, "AMServiceEnabled") && Bool(row, "AntivirusEnabled")
                        && Bool(row, "RealTimeProtectionEnabled");
                    snapshot.DefenderText = snapshot.DefenderEnabled ? "实时保护已开启" : "实时保护未完全开启";
                }
                else
                {
                    snapshot.DefenderText = "无法读取（可能由第三方安全软件接管）";
                }
            }
            catch
            {
                snapshot.DefenderText = "无法读取";
            }
        }

        private static bool Bool(Dictionary<string, object> row, string key)
        {
            object value;
            if (row == null || !row.TryGetValue(key, out value) || value == null) return false;
            if (value is bool) return (bool)value;
            bool parsed;
            return bool.TryParse(value.ToString(), out parsed) && parsed;
        }

        private static void FillStartupAndCounts(HealthSnapshot snapshot)
        {
            try
            {
                snapshot.StartupCount = StartupInventory.Scan(false).Count;
            }
            catch
            {
                snapshot.StartupCount = 0;
            }
            try
            {
                snapshot.ServiceCount = ServiceController.GetServices().Length;
            }
            catch
            {
                snapshot.ServiceCount = 0;
            }
            try
            {
                snapshot.ProcessCount = Process.GetProcesses().Length;
            }
            catch
            {
                snapshot.ProcessCount = 0;
            }
        }

        private static void FillTempAndRecycle(HealthSnapshot snapshot)
        {
            snapshot.TempBytes = MeasureFolder(Path.GetTempPath(), 25000);
            snapshot.TempText = SystemManagerFormat.Bytes(snapshot.TempBytes);
            long bytes;
            int items;
            if (CleanupNative.TryGetRecycleBinSize(out bytes, out items))
            {
                snapshot.RecycleBytes = bytes;
            }
            snapshot.RecycleText = SystemManagerFormat.Bytes(snapshot.RecycleBytes);
        }

        private static long MeasureFolder(string folder, int maxFiles)
        {
            long total = 0;
            var count = 0;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; } catch { }
                    if (++count >= maxFiles) break;
                }
            }
            catch
            {
            }
            return total;
        }

        public static bool IsPendingReboot()
        {
            if (RegistryUtil.ValueExists("HKLM",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending", ""))
            {
                return true;
            }
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
                {
                    if (key != null) return true;
                }
            }
            catch
            {
            }
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
                {
                    if (key != null) return true;
                }
            }
            catch
            {
            }
            var pending = RegistryUtil.ReadValue("HKLM",
                @"SYSTEM\CurrentControlSet\Control\Session Manager", "PendingFileRenameOperations");
            if (pending is string[] && ((string[])pending).Length > 0) return true;
            return false;
        }

        public static BatterySnapshot ReadBattery()
        {
            var battery = new BatterySnapshot();
            try
            {
                var row = Wmi.First("SELECT EstimatedChargeRemaining, BatteryStatus, Name, Chemistry " +
                    "FROM Win32_Battery");
                if (row == null)
                {
                    battery.Present = false;
                    return battery;
                }
                battery.Present = true;
                battery.ChargePercent = Wmi.Int(row, "EstimatedChargeRemaining");
                var status = Wmi.Int(row, "BatteryStatus");
                battery.Status = BatteryStatusText(status);
                battery.Manufacturer = Wmi.Str(row, "Name");
                battery.Chemistry = Wmi.Str(row, "Chemistry");
            }
            catch
            {
                battery.Present = false;
                return battery;
            }

            try
            {
                var temp = Path.Combine(Path.GetTempPath(), "SmartSqlTools-battery-" + Guid.NewGuid().ToString("N") + ".xml");
                var result = ShellRunner.Run(Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                    "/batteryreport /xml /output \"" + temp + "\"", 20000);
                if (File.Exists(temp))
                {
                    var doc = XDocument.Load(temp);
                    var batteryNode = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "Battery");
                    if (batteryNode != null)
                    {
                        battery.DesignCapacityMwh = ReadLong(batteryNode, "DesignCapacity");
                        battery.FullChargeCapacityMwh = ReadLong(batteryNode, "FullChargeCapacity");
                        battery.CycleCount = (int)ReadLong(batteryNode, "CycleCount");
                        if (battery.DesignCapacityMwh > 0 && battery.FullChargeCapacityMwh > 0)
                        {
                            battery.WearPercent = Math.Max(0,
                                (battery.DesignCapacityMwh - battery.FullChargeCapacityMwh) * 100.0
                                / battery.DesignCapacityMwh);
                        }
                    }
                }
                if (!result.Success)
                {
                    battery.ReportError = result.Text;
                }
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
            catch (Exception ex)
            {
                battery.ReportError = ex.Message;
            }
            return battery;
        }

        private static long ReadLong(XElement parent, string name)
        {
            var node = parent.Descendants().FirstOrDefault(x => x.Name.LocalName == name);
            long value;
            return node != null && long.TryParse(node.Value, out value) ? value : 0;
        }

        private static string BatteryStatusText(int status)
        {
            switch (status)
            {
                case 1: return "放电中";
                case 2: return "交流供电";
                case 3: return "完全充电";
                case 4: return "低电量";
                case 5: return "严重低电量";
                case 6: return "充电中";
                case 7: return "充电中（高）";
                case 8: return "充电中（低）";
                case 9: return "充电中（中）";
                case 11: return "部分充电";
                default: return "未知";
            }
        }

        private static void BuildIssues(HealthSnapshot snapshot)
        {
            foreach (var disk in snapshot.Disks)
            {
                var freePercent = disk.TotalBytes <= 0 ? 100 : disk.FreeBytes * 100.0 / disk.TotalBytes;
                if (freePercent <= 10)
                {
                    snapshot.Issues.Add(new HealthIssue
                    {
                        Severity = "critical",
                        Title = disk.Name + " 空间严重不足",
                        Detail = "仅剩 " + disk.FreeText + "（" + freePercent.ToString("0.0") + "%）。",
                        ActionKey = "cleanup",
                        ActionText = "打开清理"
                    });
                }
                else if (freePercent <= 20)
                {
                    snapshot.Issues.Add(new HealthIssue
                    {
                        Severity = "warning",
                        Title = disk.Name + " 空间偏低",
                        Detail = "剩余 " + disk.FreeText + "（" + freePercent.ToString("0.0") + "%）。",
                        ActionKey = "cleanup",
                        ActionText = "打开清理"
                    });
                }
            }

            if (snapshot.MemoryUsedPercent >= 90)
            {
                snapshot.Issues.Add(new HealthIssue
                {
                    Severity = "critical", Title = "内存占用很高",
                    Detail = snapshot.MemoryText + "。可先在进程页结束不需要的程序，或清理待机内存。",
                    ActionKey = "performance", ActionText = "打开性能"
                });
            }
            else if (snapshot.MemoryUsedPercent >= 80)
            {
                snapshot.Issues.Add(new HealthIssue
                {
                    Severity = "warning", Title = "内存占用偏高",
                    Detail = snapshot.MemoryText + "。",
                    ActionKey = "performance", ActionText = "打开性能"
                });
            }

            if (snapshot.Uptime.TotalDays >= 7)
            {
                snapshot.Issues.Add(new HealthIssue
                {
                    Severity = "info", Title = "已连续运行 " + (int)snapshot.Uptime.TotalDays + " 天",
                    Detail = "长时间不重启可能积累内存碎片和待机内存，建议适时重启。",
                    ActionKey = "", ActionText = ""
                });
            }

            if (snapshot.PendingReboot)
            {
                snapshot.Issues.Add(new HealthIssue
                {
                    Severity = "warning", Title = "系统正在等待重启",
                    Detail = "Windows 更新或组件安装需要重启才能完成。",
                    ActionKey = "reboot", ActionText = "稍后重启"
                });
            }

            if (!snapshot.DefenderEnabled && !string.IsNullOrEmpty(snapshot.DefenderText)
                && snapshot.DefenderText != "未知" && !snapshot.DefenderText.StartsWith("无法读取"))
            {
                snapshot.Issues.Add(new HealthIssue
                {
                    Severity = "warning", Title = "Defender 实时保护未开启",
                    Detail = "如果安装了第三方安全软件，这一项可以忽略；否则建议在安全中心开启。",
                    ActionKey = "security", ActionText = "打开安全"
                });
            }

            if (snapshot.TempBytes >= 1024L * 1024 * 1024)
            {
                snapshot.Issues.Add(new HealthIssue
                {
                    Severity = "info", Title = "临时文件较多",
                    Detail = "临时目录约 " + snapshot.TempText + "，可在清理页安全删除 24 小时前的文件。",
                    ActionKey = "cleanup", ActionText = "打开清理"
                });
            }

            if (snapshot.RecycleBytes >= 1024L * 1024 * 1024)
            {
                snapshot.Issues.Add(new HealthIssue
                {
                    Severity = "info", Title = "回收站占用较大",
                    Detail = "回收站约 " + snapshot.RecycleText + "，确认不需要恢复后可清空。",
                    ActionKey = "cleanup", ActionText = "打开清理"
                });
            }

            if (snapshot.StartupCount >= 18)
            {
                snapshot.Issues.Add(new HealthIssue
                {
                    Severity = "info", Title = "启动项较多（" + snapshot.StartupCount + " 项）",
                    Detail = "逐项确认后再禁用不熟悉的启动项，可缩短开机时间。",
                    ActionKey = "startup", ActionText = "打开启动项"
                });
            }

            if (snapshot.Battery != null && snapshot.Battery.Present)
            {
                if (snapshot.Battery.WearPercent >= 40)
                {
                    snapshot.Issues.Add(new HealthIssue
                    {
                        Severity = "warning", Title = "电池损耗严重",
                        Detail = "设计容量 " + snapshot.Battery.DesignCapacityMwh + " mWh，当前满充容量 "
                            + snapshot.Battery.FullChargeCapacityMwh + " mWh（损耗 "
                            + snapshot.Battery.WearPercent.ToString("0.0") + "%）。",
                        ActionKey = "hardware", ActionText = "查看电池"
                    });
                }
                else if (snapshot.Battery.WearPercent >= 25)
                {
                    snapshot.Issues.Add(new HealthIssue
                    {
                        Severity = "info", Title = "电池有一定损耗",
                        Detail = "损耗约 " + snapshot.Battery.WearPercent.ToString("0.0") + "%。",
                        ActionKey = "hardware", ActionText = "查看电池"
                    });
                }
            }

            if (snapshot.Signature != null && snapshot.Signature.Trust == SignatureTrust.Unsigned)
            {
                snapshot.Issues.Add(new HealthIssue
                {
                    Severity = "info", Title = "当前构建没有 Authenticode 签名",
                    Detail = "首次运行可能出现 SmartScreen“未知发布者”提示。这不是病毒警告；可在信任中心核对 SHA-256、"
                        + "生成完整性清单，或用自有证书签名后重新发布。",
                    ActionKey = "trust", ActionText = "打开信任中心"
                });
            }
        }

        private static int ComputeScore(HealthSnapshot snapshot)
        {
            var score = 100;
            foreach (var disk in snapshot.Disks)
            {
                var free = disk.TotalBytes <= 0 ? 100 : disk.FreeBytes * 100.0 / disk.TotalBytes;
                if (free <= 10) score -= 18;
                else if (free <= 20) score -= 9;
            }
            if (snapshot.MemoryUsedPercent >= 90) score -= 15;
            else if (snapshot.MemoryUsedPercent >= 80) score -= 8;
            if (snapshot.Uptime.TotalDays >= 14) score -= 6;
            else if (snapshot.Uptime.TotalDays >= 7) score -= 3;
            if (snapshot.PendingReboot) score -= 5;
            if (!snapshot.DefenderEnabled && snapshot.DefenderText != "未知"
                && !snapshot.DefenderText.StartsWith("无法读取")) score -= 8;
            if (snapshot.StartupCount >= 25) score -= 6;
            else if (snapshot.StartupCount >= 18) score -= 3;
            if (snapshot.TempBytes >= 5L * 1024 * 1024 * 1024) score -= 5;
            else if (snapshot.TempBytes >= 1024L * 1024 * 1024) score -= 2;
            if (snapshot.RecycleBytes >= 5L * 1024 * 1024 * 1024) score -= 4;
            else if (snapshot.RecycleBytes >= 1024L * 1024 * 1024) score -= 2;
            if (snapshot.Battery != null && snapshot.Battery.Present && snapshot.Battery.WearPercent >= 40) score -= 8;
            else if (snapshot.Battery != null && snapshot.Battery.Present && snapshot.Battery.WearPercent >= 25) score -= 4;
            return Math.Max(0, Math.Min(100, score));
        }

        public sealed class TuneUpResult
        {
            public long BytesFreed { get; set; }
            public int FilesDeleted { get; set; }
            public int FailedFiles { get; set; }
            public bool DnsFlushed { get; set; }
            public string Summary { get; set; }
            public List<string> Errors { get; set; }

            public TuneUpResult()
            {
                Errors = new List<string>();
            }
        }

        public static TuneUpResult QuickTuneUp(SystemManagerSettings settings, CancellationToken token)
        {
            var result = new TuneUpResult();
            var rules = CleanupCatalog.GetAllRules()
                .Where(r => r.Risk == CleanupRisk.Safe && r.Action == CleanupAction.Delete && !r.NeedsAdmin)
                .ToList();
            if (settings != null && settings.EmptyRecycleOnTuneUp)
            {
                rules.AddRange(CleanupCatalog.GetAllRules().Where(r => r.Action == CleanupAction.EmptyRecycleBin));
            }
            var options = new CleanupOptions
            {
                MinAgeHours = 24,
                SkipCloudPlaceholders = true,
                ScanSystemDriveHogs = false,
                Token = token
            };
            var cleanup = CleanupEngine.Clean(rules, options, DeleteMode.RecycleBin, null);
            result.BytesFreed = cleanup.DeletedBytes;
            result.FilesDeleted = cleanup.DeletedFiles + cleanup.RecycledFiles;
            result.FailedFiles = cleanup.FailedFiles;
            result.Errors.AddRange(cleanup.Errors);

            var dns = ShellRunner.Run(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns", 10000);
            result.DnsFlushed = dns.Success;
            result.Summary = "已释放约 " + SystemManagerFormat.Bytes(result.BytesFreed) + "，处理 "
                + result.FilesDeleted + " 个文件"
                + (result.FailedFiles > 0 ? "，失败 " + result.FailedFiles + " 个" : "")
                + (result.DnsFlushed ? "；DNS 缓存已刷新。" : "；DNS 刷新失败。");
            return result;
        }
    }
}
