using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace SmartSqlTools.SystemManager
{
    /// <summary>
    /// 已安装软件清单（注册表 Uninstall 三个视图）与卸载。
    /// 不调用第三方卸载框架，只按 Windows 自己登记的卸载命令执行。
    /// </summary>
    public static class AppInventory
    {
        private static readonly HashSet<string> ProtectedStorePackages = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft.Windows.ShellExperienceHost",
            "Microsoft.Windows.StartMenuExperienceHost",
            "Microsoft.Windows.Search",
            "Microsoft.WindowsStore",
            "Microsoft.DesktopAppInstaller",
            "Microsoft.VCLibs.140.00",
            "Microsoft.NET.Native.Framework.1.7",
            "Microsoft.NET.Native.Framework.2.2",
            "Microsoft.NET.Native.Runtime.1.7",
            "Microsoft.NET.Native.Runtime.2.2",
            "Microsoft.UI.Xaml",
            "Microsoft.WindowsAppRuntime"
        };

        public static List<InstalledApp> Scan(bool verifySignatures = true)
        {
            var list = new List<InstalledApp>();
            ScanUninstallKey("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "HKLM 64 位",
                list, verifySignatures);
            ScanUninstallKey("HKLM", @"SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\Uninstall", "HKLM 32 位",
                list, verifySignatures);
            ScanUninstallKey("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Uninstall", "当前用户",
                list, verifySignatures);
            return list
                .GroupBy(a => (a.Name ?? "") + "|" + (a.Version ?? "") + "|" + (a.UninstallString ?? ""))
                .Select(g => g.First())
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void ScanUninstallKey(string hive, string path, string source,
            List<InstalledApp> list, bool verify)
        {
            try
            {
                using (var root = RegistryUtil.BaseKey(hive).OpenSubKey(path))
                {
                    if (root == null) return;
                    foreach (var subName in root.GetSubKeyNames())
                    {
                        try
                        {
                            using (var key = root.OpenSubKey(subName))
                            {
                                if (key == null) continue;
                                var display = Convert.ToString(key.GetValue("DisplayName")) ?? string.Empty;
                                if (string.IsNullOrWhiteSpace(display)) continue;

                                var releaseType = Convert.ToString(key.GetValue("ReleaseType")) ?? string.Empty;
                                if (releaseType.IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0
                                    || releaseType.IndexOf("Hotfix", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    continue;
                                }
                                if (!string.IsNullOrEmpty(Convert.ToString(key.GetValue("ParentKeyName"))))
                                {
                                    continue;
                                }

                                var system = Convert.ToInt32(key.GetValue("SystemComponent", 0)) == 1;
                                var noRemove = Convert.ToInt32(key.GetValue("NoRemove", 0)) == 1;
                                var publisher = Convert.ToString(key.GetValue("Publisher")) ?? string.Empty;
                                var name = display.Trim();

                                var protectedApp = system || noRemove
                                    || (publisher.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0
                                        && (name.IndexOf("Visual C++", StringComparison.OrdinalIgnoreCase) >= 0
                                            || name.IndexOf(".NET Framework", StringComparison.OrdinalIgnoreCase) >= 0
                                            || name.IndexOf("Windows SDK", StringComparison.OrdinalIgnoreCase) >= 0));

                                var item = new InstalledApp
                                {
                                    Name = name,
                                    Publisher = publisher,
                                    Version = Convert.ToString(key.GetValue("DisplayVersion")) ?? string.Empty,
                                    InstallDate = FormatInstallDate(Convert.ToString(key.GetValue("InstallDate"))),
                                    InstallLocation = Convert.ToString(key.GetValue("InstallLocation")) ?? string.Empty,
                                    UninstallString = Convert.ToString(key.GetValue("UninstallString")) ?? string.Empty,
                                    QuietUninstallString = Convert.ToString(key.GetValue("QuietUninstallString")) ?? string.Empty,
                                    SizeBytes = Convert.ToInt64(key.GetValue("EstimatedSize", 0)) * 1024L,
                                    Source = source,
                                    RegistryKey = hive + "\\" + path + "\\" + subName,
                                    IsSystemComponent = system || noRemove,
                                    IsProtected = protectedApp,
                                    IsStoreApp = false,
                                    Signature = string.Empty,
                                    SignatureDetail = string.Empty
                                };
                                item.SizeText = SystemManagerFormat.Bytes(item.SizeBytes);

                                if (verify)
                                {
                                    var exe = ResolveUninstaller(item);
                                    if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                                    {
                                        var report = SignatureInspector.Inspect(exe, false);
                                        item.Signature = report.TrustText;
                                        item.SignatureDetail = report.Detail;
                                    }
                                }
                                list.Add(item);
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static string ResolveUninstaller(InstalledApp app)
        {
            var command = string.IsNullOrEmpty(app.QuietUninstallString)
                ? app.UninstallString
                : app.QuietUninstallString;
            if (CommandLineUtil.LooksLikeMsix(command))
            {
                return Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            }
            var exe = CommandLineUtil.ResolveExecutable(command);
            if (!string.IsNullOrEmpty(exe) && exe.IndexOf('\\') < 0)
            {
                var inSystem = Path.Combine(Environment.SystemDirectory, exe);
                if (File.Exists(inSystem)) return inSystem;
            }
            return exe;
        }

        private static string FormatInstallDate(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var text = raw.Trim();
            if (text.Length == 8)
            {
                DateTime parsed;
                if (DateTime.TryParseExact(text, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out parsed))
                {
                    return parsed.ToString("yyyy-MM-dd");
                }
            }
            return text;
        }

        /// <summary>按登记的卸载命令启动卸载程序；不等待它结束，UAC 由 shell 负责。</summary>
        public static bool Uninstall(InstalledApp app, bool quiet, out string error)
        {
            error = string.Empty;
            if (app == null) { error = "没有选择软件。"; return false; }
            if (app.IsSystemComponent || app.IsProtected)
            {
                error = "这是系统组件或运行时，不在卸载工具里处理。请到“设置 → 应用”中操作。";
                return false;
            }
            var command = quiet && !string.IsNullOrWhiteSpace(app.QuietUninstallString)
                ? app.QuietUninstallString
                : app.UninstallString;
            if (string.IsNullOrWhiteSpace(command))
            {
                error = "这个软件没有登记卸载命令，可能是便携版或损坏的安装记录。";
                return false;
            }

            try
            {
                var start = new ProcessStartInfo
                {
                    UseShellExecute = true
                };
                if (CommandLineUtil.LooksLikeMsix(command))
                {
                    var guid = CommandLineUtil.FirstGuid(command);
                    if (string.IsNullOrEmpty(guid))
                    {
                        error = "MSI 卸载命令里没有找到产品代码。";
                        return false;
                    }
                    start.FileName = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
                    start.Arguments = "/X" + guid + (quiet ? " /qn /norestart" : string.Empty);
                }
                else
                {
                    string fileName;
                    string arguments;
                    CommandLineUtil.SplitCommand(command, out fileName, out arguments);
                    if (string.IsNullOrWhiteSpace(fileName))
                    {
                        error = "卸载命令无法解析。";
                        return false;
                    }
                    start.FileName = fileName;
                    start.Arguments = arguments;
                }
                if (!string.IsNullOrEmpty(app.InstallLocation) && Directory.Exists(app.InstallLocation))
                {
                    start.WorkingDirectory = app.InstallLocation;
                }
                Process.Start(start);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static List<AppxPackageItem> ScanStoreApps(out string error)
        {
            error = string.Empty;
            var list = new List<AppxPackageItem>();
            var script = "$items = @(Get-AppxPackage | Select-Object Name,PackageFullName,Publisher,Version,InstallLocation);"
                + "$items | ConvertTo-Json -Compress -Depth 3";
            var result = ShellRunner.PowerShell(script, null, 120000);
            if (!result.Success)
            {
                error = result.Text;
                return list;
            }
            var rows = ShellRunner.ParseJsonList<AppxPackageItem>(result.StandardOutput);
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.Name)) continue;
                row.Publisher = NormalizePublisher(row.Publisher);
                row.IsProtected = ProtectedStorePackages.Contains(row.Name)
                    || ProtectedStorePackages.Any(p =>
                        row.Name.StartsWith(p + ".", StringComparison.OrdinalIgnoreCase));
                list.Add(row);
            }
            return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string NormalizePublisher(string publisher)
        {
            if (string.IsNullOrWhiteSpace(publisher)) return string.Empty;
            var text = publisher.Trim();
            var comma = text.IndexOf(',');
            if (comma > 0) text = text.Substring(0, comma);
            if (text.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)) text = text.Substring(3);
            return text.Trim().Trim('"');
        }

        public static bool RemoveStoreApp(AppxPackageItem app, out string error)
        {
            error = string.Empty;
            if (app == null) { error = "没有选择应用。"; return false; }
            if (app.IsProtected)
            {
                error = "这是 Windows 关键组件，不允许在这里移除。";
                return false;
            }
            var script = "Remove-AppxPackage -Package $env:SM_APPX_PACKAGE -ErrorAction Stop";
            var args = new Dictionary<string, string> { ["SM_APPX_PACKAGE"] = app.PackageFullName };
            var result = ShellRunner.PowerShell(script, args, 180000);
            if (!result.Success)
            {
                error = result.Text;
                return false;
            }
            return true;
        }
    }

    /// <summary>PnP 驱动清单，来自 Win32_PnPSignedDriver（不需要签名驱动也能读）。</summary>
    public static class DriverInventory
    {
        public static List<DriverItem> Scan()
        {
            var list = new List<DriverItem>();
            var rows = Wmi.Query("SELECT DeviceName,Manufacturer,DriverVersion,DriverDate,InfName,"
                + "IsSigned,Signer,DeviceClass FROM Win32_PnPSignedDriver");
            foreach (var row in rows)
            {
                var name = Wmi.Str(row, "DeviceName");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var date = Wmi.Date(row, "DriverDate");
                list.Add(new DriverItem
                {
                    DeviceName = name.Trim(),
                    Manufacturer = Wmi.Str(row, "Manufacturer"),
                    DriverVersion = Wmi.Str(row, "DriverVersion"),
                    DriverDate = date.HasValue ? date.Value.ToString("yyyy-MM-dd") : string.Empty,
                    InfName = Wmi.Str(row, "InfName"),
                    IsSigned = Wmi.Bool(row, "IsSigned") ? "已签名" : "未签名",
                    Signer = Wmi.Str(row, "Signer"),
                    DeviceClass = Wmi.Str(row, "DeviceClass")
                });
            }
            return list
                .OrderBy(d => d.IsSigned == "未签名" ? 0 : 1)
                .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>计划任务：列出、读取上次/下次运行、启用或禁用（不删除任务）。</summary>
    public static class TaskInventory
    {
        private const string ListScript = "$items = @(Get-ScheduledTask | Select-Object "
            + "TaskName,TaskPath,@{N='State';E={[string]$_.State}},Author,Description);"
            + "$items | ConvertTo-Json -Compress -Depth 3";

        public static List<ScheduledTaskItem> Scan(out string error)
        {
            error = string.Empty;
            var result = ShellRunner.PowerShell(ListScript, null, 120000);
            if (!result.Success)
            {
                error = result.Text;
                return new List<ScheduledTaskItem>();
            }
            var list = ShellRunner.ParseJsonList<ScheduledTaskItem>(result.StandardOutput);
            return list.OrderBy(t => t.TaskPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static ScheduledTaskItem LoadRunInfo(ScheduledTaskItem task)
        {
            if (task == null) return null;
            var script = "$n=[System.Management.Automation.WildcardPattern]::Escape($env:SM_TASK_NAME);"
                + "$p=[System.Management.Automation.WildcardPattern]::Escape($env:SM_TASK_PATH);"
                + "$i=Get-ScheduledTaskInfo -TaskName $n -TaskPath $p -ErrorAction Stop;"
                + "[PSCustomObject]@{ LastRun=$(if ($i.LastRunTime) "
                + "{ $i.LastRunTime.ToString('yyyy-MM-dd HH:mm:ss') } else { '' }); "
                + "NextRun=$(if ($i.NextRunTime) { $i.NextRunTime.ToString('yyyy-MM-dd HH:mm:ss') } else { '' }) } "
                + "| ConvertTo-Json -Compress";
            var args = new Dictionary<string, string>
            {
                ["SM_TASK_NAME"] = task.Name ?? string.Empty,
                ["SM_TASK_PATH"] = task.TaskPath ?? "\\"
            };
            var result = ShellRunner.PowerShell(script, args, 30000);
            if (!result.Success) return task;
            var row = ShellRunner.ParseJsonObject<Dictionary<string, object>>(result.StandardOutput);
            if (row == null) return task;
            task.LastRun = Value(row, "LastRun");
            task.NextRun = Value(row, "NextRun");
            if (task.LastRun != null && task.LastRun.StartsWith("1601", StringComparison.Ordinal))
            {
                task.LastRun = "从未运行";
            }
            return task;
        }

        private static string Value(Dictionary<string, object> row, string key)
        {
            object value;
            return row != null && row.TryGetValue(key, out value) && value != null ? value.ToString() : string.Empty;
        }

        public static bool SetEnabled(ScheduledTaskItem task, bool enabled, out string error)
        {
            error = string.Empty;
            if (task == null) { error = "没有选择任务。"; return false; }
            var script = "$n=[System.Management.Automation.WildcardPattern]::Escape($env:SM_TASK_NAME);"
                + "$p=[System.Management.Automation.WildcardPattern]::Escape($env:SM_TASK_PATH);"
                + "if ($env:SM_TASK_ENABLE -eq '1') "
                + "{ Enable-ScheduledTask -TaskName $n -TaskPath $p -ErrorAction Stop | Out-Null } "
                + "else { Disable-ScheduledTask -TaskName $n -TaskPath $p -ErrorAction Stop | Out-Null };"
                + "$t=Get-ScheduledTask -TaskName $n -TaskPath $p -ErrorAction Stop;"
                + "[PSCustomObject]@{ State=[string]$t.State } | ConvertTo-Json -Compress";
            var args = new Dictionary<string, string>
            {
                ["SM_TASK_NAME"] = task.Name ?? string.Empty,
                ["SM_TASK_PATH"] = task.TaskPath ?? "\\",
                ["SM_TASK_ENABLE"] = enabled ? "1" : "0"
            };
            var result = ShellRunner.PowerShell(script, args, 30000);
            if (!result.Success)
            {
                error = result.Text;
                return false;
            }
            var row = ShellRunner.ParseJsonObject<Dictionary<string, object>>(result.StandardOutput);
            var state = Value(row, "State");
            if (string.IsNullOrEmpty(state))
            {
                error = "任务状态读取失败。";
                return false;
            }
            task.State = state;
            var expected = enabled
                ? !string.Equals(state, "Disabled", StringComparison.OrdinalIgnoreCase)
                : string.Equals(state, "Disabled", StringComparison.OrdinalIgnoreCase);
            if (!expected)
            {
                error = "修改没有生效（可能需要管理员权限），当前状态：" + state + "。";
                return false;
            }
            return true;
        }
    }

    /// <summary>系统还原点：列出、创建、恢复。创建/恢复需要管理员，恢复会重启。</summary>
    public static class RestorePointInventory
    {
        public static List<RestorePointItem> Scan(out string error)
        {
            error = string.Empty;
            var script = "$points=@(Get-ComputerRestorePoint -ErrorAction Stop);"
                + "$out=foreach ($p in $points) { [PSCustomObject]@{ "
                + "SequenceNumber=[int]$p.SequenceNumber; Description=[string]$p.Description; "
                + "CreationTime=$p.ConvertToDateTime($p.CreationTime).ToString('yyyy-MM-dd HH:mm:ss'); "
                + "Type=[string]$p.RestorePointType; EventType=[string]$p.EventType } };"
                + "$out | ConvertTo-Json -Compress -Depth 3";
            var result = ShellRunner.PowerShell(script, null, 90000);
            if (!result.Success)
            {
                error = result.Text;
                return new List<RestorePointItem>();
            }
            var list = ShellRunner.ParseJsonList<RestorePointItem>(result.StandardOutput);
            foreach (var item in list)
            {
                item.Type = RestorePointTypeText(item.Type);
            }
            return list.OrderByDescending(p => p.SequenceNumber).ToList();
        }

        private static string RestorePointTypeText(string raw)
        {
            switch (raw)
            {
                case "0": return "应用安装";
                case "1": return "应用卸载";
                case "2": return "设备驱动安装";
                case "3": return "系统设置修改";
                case "4": return "操作取消";
                case "5": return "备份恢复";
                case "6": return "还原点";
                case "7": return "系统检查点";
                case "10": return "系统启动";
                case "11": return "还原操作";
                case "12": return "安装更新";
                case "13": return "安装即插即用驱动";
                case "14": return "策略安装";
                case "15": return "系统更新";
                default: return raw;
            }
        }

        public static bool Create(string description, out string error)
        {
            error = string.Empty;
            var text = (description ?? string.Empty).Trim().Replace("\r", " ").Replace("\n", " ");
            if (string.IsNullOrEmpty(text))
            {
                error = "请输入还原点描述。";
                return false;
            }
            if (text.Length > 64) text = text.Substring(0, 64);

            // Windows 每个系统盘 24 小时只允许一个检查点；已有保护开启时 Enable 失败可忽略。
            var script = "$drive=$env:SystemDrive + '\\';"
                + "try { Enable-ComputerRestore -Drive $drive -ErrorAction Stop } catch { };"
                + "Checkpoint-Computer -Description $env:SM_RP_DESC -RestorePointType 'MODIFY_SETTINGS' "
                + "-ErrorAction Stop";
            var args = new Dictionary<string, string> { ["SM_RP_DESC"] = text };
            var result = ShellRunner.PowerShell(script, args, 300000);
            if (!result.Success)
            {
                error = result.Text;
                if (string.IsNullOrEmpty(error) && result.TimedOut) error = "创建还原点超时。";
                return false;
            }
            return true;
        }

        public static bool Restore(int sequenceNumber, out string error)
        {
            error = string.Empty;
            if (sequenceNumber <= 0)
            {
                error = "无效的还原点序号。";
                return false;
            }
            var script = "Restore-Computer -RestorePoint ([int]$env:SM_RP_SEQ) -Confirm:$false "
                + "-ErrorAction Stop";
            var args = new Dictionary<string, string> { ["SM_RP_SEQ"] = sequenceNumber.ToString() };
            var result = ShellRunner.PowerShell(script, args, 120000);
            if (!result.Success)
            {
                error = result.Text;
                return false;
            }
            return true;
        }
    }

    /// <summary>Windows 更新：通过系统自带的 Microsoft.Update.Session COM，不依赖第三方模块。</summary>
    public static class UpdateInventory
    {
        private const string SearchScript =
            "$session=New-Object -ComObject Microsoft.Update.Session;"
            + "$searcher=$session.CreateUpdateSearcher();"
            + "$result=$searcher.Search('IsInstalled=0 and IsHidden=0');"
            + "$items=@();foreach ($u in $result.Updates) {"
            + "$kb=@();foreach ($k in $u.KBArticleIDs) { $kb += ('KB' + $k) };"
            + "$items += [PSCustomObject]@{ Title=[string]$u.Title; Kb=($kb -join ', '); "
            + "SizeBytes=[long]$u.MaxDownloadSize; Downloaded=[bool]$u.IsDownloaded; "
            + "Severity=[string]$u.MsrcSeverity } };"
            + "$items | ConvertTo-Json -Compress -Depth 3";

        public static List<WindowsUpdateItem> Search(out string error)
        {
            error = string.Empty;
            var result = ShellRunner.PowerShell(SearchScript, null, 300000);
            if (!result.Success)
            {
                error = result.Text;
                return new List<WindowsUpdateItem>();
            }
            var list = ShellRunner.ParseJsonList<WindowsUpdateItem>(result.StandardOutput);
            foreach (var item in list)
            {
                item.SizeText = SystemManagerFormat.Bytes(item.SizeBytes);
                if (string.IsNullOrWhiteSpace(item.Severity)) item.Severity = "未分级";
            }
            return list.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static ShellResult Install(IList<string> titles, CancellationToken token)
        {
            var script =
                "$titles=@($env:SM_WU_TITLES -split \"`n\" | Where-Object { $_ -ne '' });"
                + "if ($titles.Count -eq 0) { Write-Output '没有选择更新。'; exit 2 };"
                + "$session=New-Object -ComObject Microsoft.Update.Session;"
                + "$searcher=$session.CreateUpdateSearcher();"
                + "$result=$searcher.Search('IsInstalled=0 and IsHidden=0');"
                + "$coll=New-Object -ComObject Microsoft.Update.UpdateColl;"
                + "foreach ($u in $result.Updates) {"
                + "if ($titles -contains [string]$u.Title) {"
                + "if (-not $u.EulaAccepted) { $u.AcceptEula() | Out-Null };"
                + "$coll.Add($u) | Out-Null } };"
                + "if ($coll.Count -eq 0) { Write-Output '没有匹配到可安装的更新。'; exit 3 };"
                + "Write-Output ('正在下载 ' + $coll.Count + ' 个更新...');"
                + "$downloader=$session.CreateUpdateDownloader();$downloader.Updates=$coll;"
                + "$downloader.Download() | Out-Null;"
                + "Write-Output '下载完成，正在安装...';"
                + "$installer=$session.CreateUpdateInstaller();$installer.Updates=$coll;"
                + "$installResult=$installer.Install();"
                + "Write-Output ('结果代码: ' + $installResult.ResultCode);"
                + "Write-Output ('需要重启: ' + $installResult.RebootRequired)";
            var args = new Dictionary<string, string>
            {
                ["SM_WU_TITLES"] = string.Join("\n", titles ?? new List<string>())
            };
            return ShellRunner.PowerShell(script, args, 3600000, token);
        }

        public static List<HotFixItem> InstalledHotFixes(out string error)
        {
            error = string.Empty;
            var script = "$items=@(Get-HotFix | Sort-Object InstalledOn -Descending | Select-Object "
                + "HotFixID,Description,@{N='InstalledOn';E={$(if ($_.InstalledOn) "
                + "{ $_.InstalledOn.ToString('yyyy-MM-dd') } else { '' })}},InstalledBy);"
                + "$items | ConvertTo-Json -Compress -Depth 3";
            var result = ShellRunner.PowerShell(script, null, 120000);
            if (!result.Success)
            {
                error = result.Text;
                return new List<HotFixItem>();
            }
            return ShellRunner.ParseJsonList<HotFixItem>(result.StandardOutput);
        }
    }
}
