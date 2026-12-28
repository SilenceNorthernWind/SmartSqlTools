using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace SmartSqlTools.SystemManager
{
    /// <summary>
    /// 资源管理器右键菜单：文件/目录/背景/驱动器菜单项，以及 shellex 扩展。
    /// 只做可逆的启用/禁用（LegacyDisable / Shell Extensions\Blocked），从不删除键。
    /// </summary>
    public static class ContextMenuInventory
    {
        private const string BlockedPath =
            @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";

        private sealed class VerbRoot
        {
            public string Path;
            public string Scope;
        }

        private static readonly VerbRoot[] VerbRoots =
        {
            new VerbRoot { Path = @"Software\Classes\*\shell", Scope = "所有文件" },
            new VerbRoot { Path = @"Software\Classes\AllFilesystemObjects\shell", Scope = "所有文件系统对象" },
            new VerbRoot { Path = @"Software\Classes\Directory\shell", Scope = "目录" },
            new VerbRoot { Path = @"Software\Classes\Directory\Background\shell", Scope = "目录背景" },
            new VerbRoot { Path = @"Software\Classes\Folder\shell", Scope = "文件夹" },
            new VerbRoot { Path = @"Software\Classes\Drive\shell", Scope = "驱动器" }
        };

        private static readonly VerbRoot[] AddonRoots =
        {
            new VerbRoot { Path = @"Software\Classes\*\shellex\ContextMenuHandlers", Scope = "所有文件" },
            new VerbRoot { Path = @"Software\Classes\Directory\shellex\ContextMenuHandlers", Scope = "目录" },
            new VerbRoot { Path = @"Software\Classes\Directory\Background\shellex\ContextMenuHandlers", Scope = "目录背景" },
            new VerbRoot { Path = @"Software\Classes\Folder\shellex\ContextMenuHandlers", Scope = "文件夹" },
            new VerbRoot { Path = @"Software\Classes\Drive\shellex\ContextMenuHandlers", Scope = "驱动器" }
        };

        public static List<ContextMenuEntry> Scan()
        {
            var list = new List<ContextMenuEntry>();
            foreach (var hive in new[] { "HKCU", "HKLM" })
            {
                foreach (var root in VerbRoots)
                {
                    ScanVerbs(hive, root, list);
                }
                foreach (var root in AddonRoots)
                {
                    ScanAddons(hive, root, list);
                }
            }
            return list
                .OrderBy(e => e.IsAddon ? 1 : 0)
                .ThenBy(e => e.Scope, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void ScanVerbs(string hive, VerbRoot root, List<ContextMenuEntry> list)
        {
            try
            {
                using (var key = RegistryUtil.BaseKey(hive).OpenSubKey(root.Path))
                {
                    if (key == null) return;
                    foreach (var subName in key.GetSubKeyNames())
                    {
                        try
                        {
                            using (var verb = key.OpenSubKey(subName))
                            {
                                if (verb == null) continue;
                                var display = RegistryUtil.ResolveIndirectString(
                                    Convert.ToString(verb.GetValue("MUIVerb")) ?? Convert.ToString(verb.GetValue("")));
                                if (string.IsNullOrWhiteSpace(display)) display = subName;
                                var command = string.Empty;
                                using (var cmd = verb.OpenSubKey("command"))
                                {
                                    if (cmd != null) command = Convert.ToString(cmd.GetValue("")) ?? string.Empty;
                                }
                                var enabled = !HasValue(verb, "LegacyDisable") && !HasValue(verb, "ProgrammaticAccessOnly");
                                list.Add(new ContextMenuEntry
                                {
                                    Hive = hive,
                                    KeyPath = root.Path + "\\" + subName,
                                    Scope = root.Scope,
                                    Name = display,
                                    Command = command,
                                    Enabled = enabled,
                                    IsAddon = false,
                                    Clsid = string.Empty
                                });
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

        private static bool HasValue(RegistryKey key, string name)
        {
            try { return key.GetValueNames().Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)); }
            catch { return false; }
        }

        private static void ScanAddons(string hive, VerbRoot root, List<ContextMenuEntry> list)
        {
            try
            {
                using (var key = RegistryUtil.BaseKey(hive).OpenSubKey(root.Path))
                {
                    if (key == null) return;
                    foreach (var subName in key.GetSubKeyNames())
                    {
                        try
                        {
                            using (var handler = key.OpenSubKey(subName))
                            {
                                if (handler == null) continue;
                                var clsid = CommandLineUtil.FirstGuid(Convert.ToString(handler.GetValue("")));
                                if (string.IsNullOrEmpty(clsid)) continue;
                                var dll = ReadInprocServer(clsid);
                                var name = subName;
                                if (name.StartsWith("{", StringComparison.Ordinal))
                                {
                                    var friendly = ReadClsidName(clsid);
                                    if (!string.IsNullOrWhiteSpace(friendly)) name = friendly;
                                    else if (!string.IsNullOrEmpty(dll))
                                    {
                                        try
                                        {
                                            var info = FileVersionInfo.GetVersionInfo(dll);
                                            if (!string.IsNullOrWhiteSpace(info.FileDescription)) name = info.FileDescription;
                                        }
                                        catch
                                        {
                                        }
                                    }
                                }
                                var enabled = !RegistryUtil.ValueExists("HKLM", BlockedPath, clsid)
                                    && !RegistryUtil.ValueExists("HKCU", BlockedPath, clsid);
                                list.Add(new ContextMenuEntry
                                {
                                    Hive = hive,
                                    KeyPath = root.Path + "\\" + subName,
                                    Scope = root.Scope,
                                    Name = name,
                                    Command = dll,
                                    Enabled = enabled,
                                    IsAddon = true,
                                    Clsid = clsid
                                });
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

        private static string ReadClsidName(string clsid)
        {
            try
            {
                using (var key = Registry.ClassesRoot.OpenSubKey("CLSID\\" + clsid))
                {
                    return key == null ? string.Empty : Convert.ToString(key.GetValue("")) ?? string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ReadInprocServer(string clsid)
        {
            try
            {
                using (var key = Registry.ClassesRoot.OpenSubKey("CLSID\\" + clsid + "\\InprocServer32"))
                {
                    if (key == null) return string.Empty;
                    return Environment.ExpandEnvironmentVariables(Convert.ToString(key.GetValue("")) ?? string.Empty);
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        public static bool SetEnabled(ContextMenuEntry entry, bool enabled, out string error)
        {
            error = string.Empty;
            if (entry == null) { error = "没有选择菜单项。"; return false; }

            if (entry.IsAddon)
            {
                if (string.IsNullOrEmpty(entry.Clsid))
                {
                    error = "这个扩展没有 CLSID，无法切换。";
                    return false;
                }
                try
                {
                    using (var key = RegistryUtil.BaseKey(entry.Hive).CreateSubKey(BlockedPath))
                    {
                        if (key == null)
                        {
                            error = "没有权限写入 Shell Extensions\\Blocked。";
                            return false;
                        }
                        if (enabled) key.DeleteValue(entry.Clsid, false);
                        else key.SetValue(entry.Clsid, string.Empty, RegistryValueKind.String);
                    }
                    // 另一个视图可能也有同名拦截，一并清掉，避免“启用了却不出现”。
                    if (enabled)
                    {
                        var other = string.Equals(entry.Hive, "HKLM", StringComparison.OrdinalIgnoreCase) ? "HKCU" : "HKLM";
                        RegistryUtil.DeleteValue(other, BlockedPath, entry.Clsid);
                    }
                    entry.Enabled = enabled;
                    return true;
                }
                catch (UnauthorizedAccessException)
                {
                    error = "拒绝访问：修改所有用户的右键扩展需要管理员权限。";
                    return false;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
            }

            try
            {
                using (var key = RegistryUtil.BaseKey(entry.Hive).OpenSubKey(entry.KeyPath, true))
                {
                    if (key == null)
                    {
                        error = "菜单键不存在或没有写权限" + (entry.Hive == "HKLM" ? "（需要管理员）" : "") + "。";
                        return false;
                    }
                    if (enabled) key.DeleteValue("LegacyDisable", false);
                    else key.SetValue("LegacyDisable", string.Empty, RegistryValueKind.String);
                }
                entry.Enabled = enabled;
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                error = "拒绝访问：修改所有用户的右键菜单需要管理员权限。";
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
    /// 应用拦截：IFEO 的 Debugger 指向一个不存在的哨兵文件，Windows 启动目标时就会失败。
    /// 只识别/清除自己写入的拦截，绝不覆盖其他软件设置的 Debugger。
    /// </summary>
    public static class AppBlockerInventory
    {
        private const string IfeoPath =
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

        private static readonly string Sentinel =
            Path.Combine(Environment.SystemDirectory, "SmartSqlTools_Blocked.exe");

        private static readonly HashSet<string> CriticalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer.exe", "svchost.exe", "csrss.exe", "winlogon.exe", "lsass.exe", "services.exe",
            "wininit.exe", "smss.exe", "userinit.exe", "logonui.exe", "dwm.exe", "consent.exe",
            "taskhostw.exe", "sihost.exe", "ctfmon.exe", "fontdrvhost.exe", "audiodg.exe", "spoolsv.exe",
            "searchindexer.exe", "wmiprvse.exe", "dllhost.exe", "conhost.exe", "runtimebroker.exe",
            "shellexperiencehost.exe", "startmenuexperiencehost.exe", "textinputhost.exe",
            "securityhealthservice.exe", "smartscreen.exe", "mpdefendercoreservice.exe",
            "tac-server.exe", "tac-cli.exe", "qodercli.exe", "node.exe", "xlsmart.exe",
            "xlsmarttray.exe", "xlsmartui.exe", "xlsmartservice.exe", "smartSqlTools.exe"
        };

        public static List<BlockedApp> Scan()
        {
            var list = new List<BlockedApp>();
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(IfeoPath))
                {
                    if (key == null) return list;
                    foreach (var name in key.GetSubKeyNames())
                    {
                        try
                        {
                            using (var sub = key.OpenSubKey(name))
                            {
                                if (sub == null) continue;
                                var debugger = Convert.ToString(sub.GetValue("Debugger")) ?? string.Empty;
                                if (!IsOwnBlock(debugger)) continue;
                                list.Add(new BlockedApp
                                {
                                    ExeName = name,
                                    Debugger = debugger,
                                    Unrecoverable = IsCritical(name)
                                });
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
            return list.OrderBy(b => b.ExeName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool IsOwnBlock(string debugger)
        {
            if (string.IsNullOrWhiteSpace(debugger)) return false;
            return debugger.EndsWith("SmartSqlTools_Blocked.exe", StringComparison.OrdinalIgnoreCase)
                || debugger.EndsWith("SysManager_Blocked.exe", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsCritical(string exeName)
        {
            if (string.IsNullOrWhiteSpace(exeName)) return false;
            if (CriticalNames.Contains(exeName)) return true;
            var bare = exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? exeName.Substring(0, exeName.Length - 4)
                : exeName;
            return ProcessGuard.IsProtectedName(bare);
        }

        public static bool Block(string exeName, out string error)
        {
            error = string.Empty;
            var name = (exeName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name))
            {
                error = "请输入要拦截的文件名，例如 game.exe。";
                return false;
            }
            if (name.IndexOf('\\') >= 0 || name.IndexOf('/') >= 0 || name.IndexOf(':') >= 0
                || name.IndexOf('"') >= 0 || name.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                error = "这里只接受单个文件名，不接受路径。";
                return false;
            }
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = "文件名包含无效字符。";
                return false;
            }
            if (IsCritical(name))
            {
                error = "这是系统关键进程或受保护进程（tac / qoder / XLSmart / 天禧相关），不允许拦截。";
                return false;
            }
            if (string.Equals(name, CurrentExeName(), StringComparison.OrdinalIgnoreCase))
            {
                error = "不能拦截 SmartSqlTools 自身，否则下次将无法打开本工具解除拦截。";
                return false;
            }

            try
            {
                using (var root = Registry.LocalMachine.CreateSubKey(IfeoPath))
                {
                    if (root == null)
                    {
                        error = "没有权限写入 IFEO（需要管理员权限）。";
                        return false;
                    }
                    using (var key = root.CreateSubKey(name))
                    {
                        if (key == null)
                        {
                            error = "无法创建 IFEO 子键。";
                            return false;
                        }
                        var existing = Convert.ToString(key.GetValue("Debugger")) ?? string.Empty;
                        if (!string.IsNullOrEmpty(existing) && !IsOwnBlock(existing))
                        {
                            error = "这个程序已经有其他调试器/拦截设置，本工具不会覆盖它。";
                            return false;
                        }
                        key.SetValue("Debugger", Sentinel, RegistryValueKind.String);
                    }
                }
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                error = "拒绝访问：拦截应用需要管理员权限。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool Unblock(string exeName, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(exeName))
            {
                error = "没有选择要解除拦截的程序。";
                return false;
            }
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(IfeoPath + "\\" + exeName, true))
                {
                    if (key == null)
                    {
                        error = "找不到该程序的拦截记录。";
                        return false;
                    }
                    var debugger = Convert.ToString(key.GetValue("Debugger")) ?? string.Empty;
                    if (!IsOwnBlock(debugger))
                    {
                        error = "这个 Debugger 不是本工具写入的，不会去动它。";
                        return false;
                    }
                    key.DeleteValue("Debugger", false);
                }
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                error = "拒绝访问：解除拦截需要管理员权限。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string CurrentExeName()
        {
            try
            {
                var path = Process.GetCurrentProcess().MainModule != null
                    ? Process.GetCurrentProcess().MainModule.FileName
                    : string.Empty;
                return string.IsNullOrEmpty(path) ? "SmartSqlTools.exe" : Path.GetFileName(path);
            }
            catch
            {
                return "SmartSqlTools.exe";
            }
        }
    }

    /// <summary>Defender 状态与操作（快速扫描、更新签名、实时保护开关）。</summary>
    public static class DefenderInventory
    {
        public static DefenderSnapshot GetStatus()
        {
            var snapshot = new DefenderSnapshot();
            var script = "try { $s=Get-MpComputerStatus -ErrorAction Stop; $p=Get-MpPreference -ErrorAction Stop;"
                + "$bm=$true; if ($p.PSObject.Properties['DisableBehaviorMonitoring']) "
                + "{ $bm = -not [bool]$p.DisableBehaviorMonitoring };"
                + "[PSCustomObject]@{ "
                + "AmServiceEnabled=[bool]$s.AMServiceEnabled; "
                + "AntivirusEnabled=[bool]$s.AntivirusEnabled; "
                + "RealTimeProtectionEnabled=[bool]$s.RealTimeProtectionEnabled; "
                + "IsTamperProtected=[bool]$s.IsTamperProtected; "
                + "NetworkInspectionEnabled=[bool]$s.NISEnabled; "
                + "BehaviorMonitorEnabled=[bool]$bm; "
                + "SignatureVersion=[string]$s.AntivirusSignatureVersion; "
                + "SignatureAge=[int]$s.AntivirusSignatureAge; "
                + "QuickScanStart=$(if ($s.QuickScanStartTime) "
                + "{ $s.QuickScanStartTime.ToString('yyyy-MM-dd HH:mm') } else { '' }); "
                + "FullScanStart=$(if ($s.FullScanStartTime) "
                + "{ $s.FullScanStartTime.ToString('yyyy-MM-dd HH:mm') } else { '' }); "
                + "LastQuickScan=$(if ($s.QuickScanEndTime) "
                + "{ $s.QuickScanEndTime.ToString('yyyy-MM-dd HH:mm') } else { '' }); "
                + "LastFullScan=$(if ($s.FullScanEndTime) "
                + "{ $s.FullScanEndTime.ToString('yyyy-MM-dd HH:mm') } else { '' }) } "
                + "| ConvertTo-Json -Compress } catch { Write-Output ('ERROR: ' + $_.Exception.Message) }";
            var result = ShellRunner.PowerShell(script, null, 60000);
            if (!result.Success)
            {
                snapshot.Error = result.Text;
                return snapshot;
            }
            var output = (result.StandardOutput ?? string.Empty).Trim();
            if (output.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase))
            {
                snapshot.Error = output.Substring(6).Trim();
                return snapshot;
            }
            var row = ShellRunner.ParseJsonObject<Dictionary<string, object>>(output);
            if (row == null)
            {
                snapshot.Error = "无法解析 Defender 状态。";
                return snapshot;
            }
            snapshot.AmServiceEnabled = Bool(row, "AmServiceEnabled");
            snapshot.AntivirusEnabled = Bool(row, "AntivirusEnabled");
            snapshot.RealTimeProtectionEnabled = Bool(row, "RealTimeProtectionEnabled");
            snapshot.IsTamperProtected = Bool(row, "IsTamperProtected");
            snapshot.NetworkInspectionEnabled = Bool(row, "NetworkInspectionEnabled");
            snapshot.BehaviorMonitorEnabled = Bool(row, "BehaviorMonitorEnabled");
            snapshot.SignatureVersion = Text(row, "SignatureVersion");
            snapshot.SignatureAge = (int)Long(row, "SignatureAge");
            snapshot.QuickScanStart = Text(row, "QuickScanStart");
            snapshot.FullScanStart = Text(row, "FullScanStart");
            snapshot.LastQuickScan = Text(row, "LastQuickScan");
            snapshot.LastFullScan = Text(row, "LastFullScan");
            return snapshot;
        }

        private static string Text(Dictionary<string, object> row, string key)
        {
            object value;
            return row != null && row.TryGetValue(key, out value) && value != null ? value.ToString() : string.Empty;
        }

        private static long Long(Dictionary<string, object> row, string key)
        {
            object value;
            if (row == null || !row.TryGetValue(key, out value) || value == null) return 0;
            long parsed;
            return long.TryParse(value.ToString(), out parsed) ? parsed : 0;
        }

        private static bool Bool(Dictionary<string, object> row, string key)
        {
            object value;
            if (row == null || !row.TryGetValue(key, out value) || value == null) return false;
            if (value is bool) return (bool)value;
            bool parsed;
            return bool.TryParse(value.ToString(), out parsed) && parsed;
        }

        public static bool SetRealTime(bool enabled, out string error)
        {
            error = string.Empty;
            var script = "Set-MpPreference -DisableRealtimeMonitoring ($env:SM_RT -ne '1') -ErrorAction Stop;"
                + "$s=Get-MpComputerStatus -ErrorAction Stop;"
                + "[PSCustomObject]@{ RealTimeProtectionEnabled=[bool]$s.RealTimeProtectionEnabled } "
                + "| ConvertTo-Json -Compress";
            var args = new Dictionary<string, string> { ["SM_RT"] = enabled ? "1" : "0" };
            var result = ShellRunner.PowerShell(script, args, 60000);
            if (!result.Success)
            {
                error = result.Text;
                if (string.IsNullOrEmpty(error) && result.TimedOut) error = "操作超时。";
                return false;
            }
            var row = ShellRunner.ParseJsonObject<Dictionary<string, object>>(result.StandardOutput);
            if (!Bool(row, "RealTimeProtectionEnabled") && enabled)
            {
                error = "设置没有生效，可能被“篡改防护”或组策略锁定。请到 Windows 安全中心手动开启。";
                return false;
            }
            if (Bool(row, "RealTimeProtectionEnabled") && !enabled)
            {
                error = "设置没有生效，可能被“篡改防护”或组策略锁定。请到 Windows 安全中心手动关闭。";
                return false;
            }
            return true;
        }

        public static ShellResult QuickScan(CancellationToken token)
        {
            return ShellRunner.PowerShell("Start-MpScan -ScanType QuickScan -ErrorAction Stop", null,
                1800000, token);
        }

        public static ShellResult UpdateSignatures(CancellationToken token)
        {
            var script = "try { Update-MpSignature -ErrorAction Stop; Write-Output '签名更新完成。' } "
                + "catch { Update-MpSignature -UpdateSource MicrosoftUpdateServer -ErrorAction Stop; "
                + "Write-Output '已通过 Microsoft Update 完成签名更新。' }";
            return ShellRunner.PowerShell(script, null, 600000, token);
        }
    }
}
