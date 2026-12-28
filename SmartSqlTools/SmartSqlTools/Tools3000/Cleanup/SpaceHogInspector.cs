using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// 空间大户巡检（移植 BitBroom SpaceHogs）：休眠/页面文件、搜索索引、WinSxS、
    /// DriverStore、Installer、事件日志、Outlook OST、Downloads、WSL/Docker 虚拟磁盘、还原点。
    /// 只读统计，不执行删除。
    /// </summary>
    public static class SpaceHogInspector
    {
        private static readonly Regex SizeRegex = new Regex(
            @"([0-9]+(?:[.,][0-9]+)?)\s*(B|KB|MB|GB|TB)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static SpaceHogReport Inspect(bool deepScan, CancellationToken token, Action<string> status)
        {
            var report = new SpaceHogReport { CompletedAtUtc = DateTime.UtcNow };
            var systemDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";

            CheckFile(report, Path.Combine(systemDrive, "hiberfil.sys"), "休眠文件",
                "hiberfil.sys 与物理内存等大。不用休眠可执行 powercfg /h off 关闭。");
            CheckFile(report, Path.Combine(systemDrive, "pagefile.sys"), "页面文件",
                "pagefile.sys 由系统管理。可在“系统属性 → 高级 → 虚拟内存”调整大小或移到其他盘。");
            CheckFile(report, Path.Combine(systemDrive, "swapfile.sys"), "交换文件",
                "swapfile.sys 供 UWP 应用使用，通常较小。");

            token.ThrowIfCancellationRequested();
            status?.Invoke("检查回收站...");
            long recycleBytes;
            int recycleItems;
            if (CleanupNative.TryGetRecycleBinSize(out recycleBytes, out recycleItems) && recycleBytes > 0)
            {
                report.Items.Add(Item("回收站", string.Format("{0:N0} 个项目", recycleItems),
                    "回收站", recycleBytes, false, "在清理页勾选“回收站”或右键清空。"));
            }

            token.ThrowIfCancellationRequested();
            status?.Invoke("检查搜索索引...");
            AddDirectory(report, @"%ProgramData%\Microsoft\Search\Data\Applications\Windows",
                "Windows 搜索索引", 1L * 1024 * 1024 * 1024, false, token, status,
                "索引数据库。可在“索引选项 → 高级”重建或缩小索引范围。");

            AddDirectory(report, @"%LOCALAPPDATA%\CapabilityAccessManager",
                "应用能力访问记录", 512L * 1024 * 1024, false, token, status,
                "CapabilityAccessManager 数据库。删除后应用权限记录会重建。");

            token.ThrowIfCancellationRequested();
            status?.Invoke("检查事件日志...");
            AddDirectory(report, @"%SystemRoot%\System32\winevt\Logs",
                "Windows 事件日志", 1L * 1024 * 1024 * 1024, false, token, status,
                "事件日志过大时可在事件查看器中清除日志，或使用清理页的“事件日志”高级规则。");

            token.ThrowIfCancellationRequested();
            status?.Invoke("检查 Downloads...");
            AddDirectory(report, @"%USERPROFILE%\Downloads",
                "下载文件夹", 5L * 1024 * 1024 * 1024, false, token, status,
                "下载目录不会被清理工具自动删除，请手动整理。");

            CheckOutlookOst(report, token, status);
            CheckVirtualDisks(report, token, status);

            if (deepScan)
            {
                AddDirectory(report, @"%SystemRoot%\WinSxS",
                    "WinSxS 组件存储", 0, true, token, status,
                    "不要手动删除。使用 DISM /Online /Cleanup-Image /StartComponentCleanup 清理旧组件。");
                AddDirectory(report, @"%SystemRoot%\System32\DriverStore\FileRepository",
                    "驱动仓库", 2L * 1024 * 1024 * 1024, true, token, status,
                    "旧驱动可通过 pnputil 删除，建议先用“磁盘清理”或厂商工具。");
                AddDirectory(report, @"%SystemRoot%\Installer",
                    "Windows Installer 缓存", 2L * 1024 * 1024 * 1024, true, token, status,
                    "MSI/MSP 缓存，删除会导致卸载/修复失败，不建议清理。");
            }

            token.ThrowIfCancellationRequested();
            status?.Invoke("检查卷影副本...");
            AddRestorePoints(report, token);

            report.Items = report.Items.OrderByDescending(x => x.Bytes).ToList();
            if (status != null)
            {
                status("空间巡检完成，共 " + report.Items.Count + " 项");
            }
            return report;
        }

        private static void CheckFile(SpaceHogReport report, string path, string title, string advice)
        {
            try
            {
                var info = new FileInfo(CleanupPathGuard.ToExtendedPath(path));
                if (!info.Exists || info.Length <= 0)
                {
                    return;
                }
                report.Items.Add(Item(title, "固定系统文件", path, info.Length, false, advice));
            }
            catch
            {
            }
        }

        private static void AddDirectory(SpaceHogReport report, string template, string title, long threshold,
            bool deep, CancellationToken token, Action<string> status, string advice)
        {
            try
            {
                var path = CleanupPathGuard.Normalize(template);
                if (string.IsNullOrEmpty(path) || !Directory.Exists(CleanupPathGuard.ToExtendedPath(path)))
                {
                    return;
                }
                status?.Invoke("正在统计：" + title);
                int files;
                var bytes = MeasureDirectory(path, token, out files);
                if (bytes <= 0 || bytes < threshold)
                {
                    return;
                }
                report.Items.Add(Item(title, string.Format("{0:N0} 个文件", files), path, bytes, false, advice));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
            }
        }

        private static void CheckOutlookOst(SpaceHogReport report, CancellationToken token, Action<string> status)
        {
            var folders = new[]
            {
                @"%LOCALAPPDATA%\Microsoft\Outlook",
                @"%USERPROFILE%\Documents\Outlook Files"
            };
            foreach (var template in folders)
            {
                token.ThrowIfCancellationRequested();
                var folder = CleanupPathGuard.Normalize(template);
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(CleanupPathGuard.ToExtendedPath(folder)))
                {
                    continue;
                }
                try
                {
                    foreach (var file in Directory.EnumerateFiles(CleanupPathGuard.ToExtendedPath(folder), "*.ost",
                        SearchOption.TopDirectoryOnly))
                    {
                        token.ThrowIfCancellationRequested();
                        var info = new FileInfo(file);
                        if (info.Length >= 5L * 1024 * 1024 * 1024)
                        {
                            report.Items.Add(Item("Outlook 离线数据 (.ost)",
                                Path.GetFileName(file), CleanupPathGuard.Normalize(file), info.Length, false,
                                "在 Outlook 账户设置中调整“保留脱机邮件”时间，或重建 OST。删除前请确认已同步。"));
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private static void CheckVirtualDisks(SpaceHogReport report, CancellationToken token, Action<string> status)
        {
            var candidates = new List<string>();
            var packages = CleanupPathGuard.Normalize(@"%LOCALAPPDATA%\Packages");
            if (Directory.Exists(CleanupPathGuard.ToExtendedPath(packages)))
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(CleanupPathGuard.ToExtendedPath(packages)))
                    {
                        token.ThrowIfCancellationRequested();
                        var localState = Path.Combine(dir, "LocalState");
                        if (!Directory.Exists(CleanupPathGuard.ToExtendedPath(localState)))
                        {
                            continue;
                        }
                        try
                        {
                            candidates.AddRange(Directory.EnumerateFiles(
                                CleanupPathGuard.ToExtendedPath(localState), "*.vhdx", SearchOption.TopDirectoryOnly));
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
            }

            var docker = CleanupPathGuard.Normalize(@"%LOCALAPPDATA%\Docker\wsl");
            if (Directory.Exists(CleanupPathGuard.ToExtendedPath(docker)))
            {
                try
                {
                    candidates.AddRange(Directory.EnumerateFiles(CleanupPathGuard.ToExtendedPath(docker),
                        "*.vhdx", SearchOption.AllDirectories));
                }
                catch
                {
                }
            }

            foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(candidate);
                    if (!info.Exists || info.Length < 20L * 1024 * 1024 * 1024)
                    {
                        continue;
                    }
                    report.Items.Add(Item("WSL / Docker 虚拟磁盘", info.Name,
                        CleanupPathGuard.Normalize(candidate), info.Length, false,
                        "不要直接删除。可用 docker system prune、wsl --manage <发行版> --set-sparse true 或迁移到其他盘。"));
                }
                catch
                {
                }
            }
        }

        private static void AddRestorePoints(SpaceHogReport report, CancellationToken token)
        {
            try
            {
                var output = RunVssAdmin();
                if (string.IsNullOrEmpty(output))
                {
                    return;
                }
                long used = 0;
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    token.ThrowIfCancellationRequested();
                    if (line.IndexOf("已用", StringComparison.OrdinalIgnoreCase) < 0 &&
                        line.IndexOf("Used", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                    var match = SizeRegex.Match(line);
                    if (!match.Success)
                    {
                        continue;
                    }
                    long bytes;
                    if (TryParseSize(match.Groups[1].Value, match.Groups[2].Value, out bytes))
                    {
                        used += bytes;
                    }
                }
                if (used >= 512L * 1024 * 1024)
                {
                    report.Items.Add(Item("系统还原点 / 卷影副本", "vssadmin 统计", "系统保护",
                        used, false, "在“系统属性 → 系统保护 → 配置”中删除旧还原点或限制最大使用量。"));
                }
            }
            catch
            {
            }
        }

        private static string RunVssAdmin()
        {
            try
            {
                var info = new ProcessStartInfo
                {
                    FileName = "vssadmin.exe",
                    Arguments = "list shadowstorage",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Default,
                    StandardErrorEncoding = Encoding.Default
                };
                using (var process = Process.Start(info))
                {
                    if (process == null)
                    {
                        return null;
                    }
                    var output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit(6000);
                    return output;
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool TryParseSize(string number, string unit, out long bytes)
        {
            bytes = 0;
            double value;
            if (!double.TryParse(number.Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return false;
            }
            switch (unit.ToUpperInvariant())
            {
                case "B":
                    bytes = (long)value;
                    break;
                case "KB":
                    bytes = (long)(value * 1024);
                    break;
                case "MB":
                    bytes = (long)(value * 1024 * 1024);
                    break;
                case "GB":
                    bytes = (long)(value * 1024 * 1024 * 1024);
                    break;
                case "TB":
                    bytes = (long)(value * 1024 * 1024 * 1024 * 1024);
                    break;
                default:
                    return false;
            }
            return true;
        }

        private static SpaceHogItem Item(string title, string detail, string path, long bytes, bool canClean,
            string advice)
        {
            return new SpaceHogItem
            {
                Title = title,
                Detail = detail,
                Path = path,
                Bytes = bytes,
                Severity = bytes >= 10L * 1024 * 1024 * 1024
                    ? SpaceHogSeverity.Heavy
                    : bytes >= 1024L * 1024 * 1024 ? SpaceHogSeverity.Warning : SpaceHogSeverity.Info,
                CanClean = canClean,
                Advice = advice
            };
        }

        public static long MeasureDirectory(string path, CancellationToken token, out int files)
        {
            files = 0;
            long total = 0;
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(
                        CleanupPathGuard.ToExtendedPath(dir), "*", SearchOption.TopDirectoryOnly))
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var attributes = CleanupPathGuard.GetAttributes(file);
                            if (attributes == (FileAttributes)(-1) ||
                                (attributes & FileAttributes.ReparsePoint) != 0 ||
                                CleanupPathGuard.IsCloudOrOffline(attributes))
                            {
                                continue;
                            }
                            total += new FileInfo(file).Length;
                            files++;
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(
                        CleanupPathGuard.ToExtendedPath(dir), "*", SearchOption.TopDirectoryOnly))
                    {
                        var attributes = CleanupPathGuard.GetAttributes(sub);
                        if (attributes == (FileAttributes)(-1) || (attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            continue;
                        }
                        stack.Push(sub);
                    }
                }
                catch
                {
                }
            }
            return total;
        }
    }
}
