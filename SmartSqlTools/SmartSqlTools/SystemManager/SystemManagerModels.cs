using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SmartSqlTools.SystemManager
{
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        protected void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public sealed class StartupItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Publisher { get; set; }
        public string Command { get; set; }
        public string Location { get; set; }
        public string Source { get; set; }
        public bool Enabled { get; set; }
        public bool IsTask { get; set; }
        public bool IsFolder { get; set; }
        public bool IsRunOnce { get; set; }
        public bool IsPolicy { get; set; }
        public string TaskPath { get; set; }
        public string RegistryHive { get; set; }
        public string RegistryPath { get; set; }
        public string ValueName { get; set; }
        public string ApprovedValueName { get; set; }
        public string FilePath { get; set; }
        public string Signature { get; set; }
        public string SignatureDetail { get; set; }
        public string StatusText { get { return Enabled ? "已启用" : "已禁用"; } }
        public string SourceText
        {
            get
            {
                if (IsTask) return "计划任务";
                if (IsFolder) return "启动文件夹";
                return "注册表 Run";
            }
        }
    }

    public sealed class ServiceItem
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public string Description { get; set; }
        public string Status { get; set; }
        public string StartType { get; set; }
        public bool DelayedAutoStart { get; set; }
        public bool CanStop { get; set; }
        public bool IsMicrosoft { get; set; }
        public string BinaryPath { get; set; }
        public string Signature { get; set; }
        public string SignatureDetail { get; set; }
        public bool IsCritical { get; set; }
        public string StartTypeText
        {
            get { return DelayedAutoStart ? StartType + "（延迟）" : StartType; }
        }
    }

    public sealed class ProcessItem
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Company { get; set; }
        public string Path { get; set; }
        public long MemoryBytes { get; set; }
        public string MemoryText { get; set; }
        public DateTime? StartTime { get; set; }
        public string Signature { get; set; }
        public string SignatureDetail { get; set; }
        public bool IsProtected { get; set; }
        public string ProtectedReason { get; set; }
        public string StartTimeText { get { return StartTime.HasValue ? StartTime.Value.ToString("yyyy-MM-dd HH:mm:ss") : ""; } }
    }

    public sealed class InstalledApp
    {
        public string Name { get; set; }
        public string Publisher { get; set; }
        public string Version { get; set; }
        public string InstallDate { get; set; }
        public string InstallLocation { get; set; }
        public string UninstallString { get; set; }
        public string QuietUninstallString { get; set; }
        public long SizeBytes { get; set; }
        public string SizeText { get; set; }
        public string Signature { get; set; }
        public string SignatureDetail { get; set; }
        public string Source { get; set; }
        public string RegistryKey { get; set; }
        public string PackageFullName { get; set; }
        public bool IsStoreApp { get; set; }
        public bool IsSystemComponent { get; set; }
        public bool IsProtected { get; set; }
    }

    public sealed class PrivacyValue
    {
        public string Hive { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public object ProtectedValue { get; set; }
        public Microsoft.Win32.RegistryValueKind Kind { get; set; }
        public bool HadValue { get; set; }
        public object PriorValue { get; set; }
        public Microsoft.Win32.RegistryValueKind PriorKind { get; set; }
    }

    public sealed class PrivacyToggle : ObservableObject
    {
        private bool _isEnabled;
        private string _stateText;

        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        public bool NeedsAdmin { get; set; }
        public List<PrivacyValue> Values { get; set; }

        public PrivacyToggle()
        {
            Values = new List<PrivacyValue>();
        }

        public bool IsEnabled
        {
            get { return _isEnabled; }
            set
            {
                if (SetField(ref _isEnabled, value))
                {
                    StateText = value ? "已保护" : "未保护";
                }
            }
        }

        public string StateText
        {
            get { return _stateText; }
            set { SetField(ref _stateText, value); }
        }
    }

    public sealed class BrowserCleanupItem : ObservableObject
    {
        private bool _selected;

        public string Browser { get; set; }
        public string Profile { get; set; }
        public string Category { get; set; }
        public string Description { get; set; }
        public List<string> Paths { get; set; }
        public bool Sensitive { get; set; }
        public long Bytes { get; set; }
        public int Files { get; set; }
        public string SizeText { get; set; }
        public bool Selected
        {
            get { return _selected; }
            set { SetField(ref _selected, value); }
        }

        public BrowserCleanupItem()
        {
            Paths = new List<string>();
        }
    }

    public sealed class BrokenShortcut
    {
        public string Path { get; set; }
        public string Target { get; set; }
        public string Reason { get; set; }
        public long Size { get; set; }
    }

    public sealed class PingRound
    {
        public int Sequence { get; set; }
        public string Address { get; set; }
        public string Status { get; set; }
        public long RoundtripMs { get; set; }
        public int Ttl { get; set; }
    }

    public sealed class PingSummary
    {
        public string Host { get; set; }
        public string Address { get; set; }
        public int Sent { get; set; }
        public int Received { get; set; }
        public int Lost { get; set; }
        public long MinMs { get; set; }
        public long MaxMs { get; set; }
        public double AvgMs { get; set; }
        public string Error { get; set; }
        public List<PingRound> Rounds { get; set; }

        public PingSummary()
        {
            Rounds = new List<PingRound>();
        }

        public string SummaryText
        {
            get
            {
                if (!string.IsNullOrEmpty(Error)) return Error;
                return string.Format("{0}：发送 {1}，收到 {2}，丢失 {3}，最小 {4} ms / 平均 {5:0.0} ms / 最大 {6} ms",
                    Host, Sent, Received, Lost, MinMs, AvgMs, MaxMs);
            }
        }
    }

    public sealed class TracerouteHop
    {
        public int Hop { get; set; }
        public string Address { get; set; }
        public string Host { get; set; }
        public string Time1 { get; set; }
        public string Time2 { get; set; }
        public string Time3 { get; set; }
        public bool TimedOut { get; set; }
        public string Display { get { return TimedOut ? "* * *" : string.Join("  ", new[] { Time1, Time2, Time3 }); } }
    }

    public sealed class DnsLookupResult
    {
        public string Host { get; set; }
        public List<string> Addresses { get; set; }
        public string Reverse { get; set; }
        public string Error { get; set; }

        public DnsLookupResult()
        {
            Addresses = new List<string>();
        }
    }

    public sealed class SpeedTestResult
    {
        public double DownloadMbps { get; set; }
        public double UploadMbps { get; set; }
        public long LatencyMs { get; set; }
        public string Server { get; set; }
        public string Error { get; set; }
        public DateTime TestedAt { get; set; }
        public double DownloadBytes { get; set; }
        public double UploadBytes { get; set; }
    }

    public sealed class HostsEntry
    {
        public int LineNumber { get; set; }
        public string Address { get; set; }
        public string HostName { get; set; }
        public string Comment { get; set; }
        public string Raw { get; set; }
        public bool Enabled { get { return !Raw.TrimStart().StartsWith("#"); } }
    }

    public sealed class NetworkRepairResult
    {
        public string Action { get; set; }
        public bool Success { get; set; }
        public string Output { get; set; }
        public bool NeedsReboot { get; set; }
    }

    public sealed class NetworkAdapterInfo
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string Type { get; set; }
        public string Status { get; set; }
        public string SpeedText { get; set; }
        public string Addresses { get; set; }
        public string Gateway { get; set; }
        public string Dns { get; set; }
        public bool DhcpEnabled { get; set; }
        public long SpeedBitsPerSecond { get; set; }
    }

    public sealed class DriverItem
    {
        public string DeviceName { get; set; }
        public string Manufacturer { get; set; }
        public string DriverVersion { get; set; }
        public string DriverDate { get; set; }
        public string InfName { get; set; }
        public string IsSigned { get; set; }
        public string Signer { get; set; }
        public string DeviceClass { get; set; }
    }

    public sealed class BatterySnapshot
    {
        public bool Present { get; set; }
        public int ChargePercent { get; set; }
        public string Status { get; set; }
        public long DesignCapacityMwh { get; set; }
        public long FullChargeCapacityMwh { get; set; }
        public double WearPercent { get; set; }
        public int CycleCount { get; set; }
        public string Manufacturer { get; set; }
        public string Chemistry { get; set; }
        public string ReportPath { get; set; }
        public string ReportError { get; set; }
        public string HealthText
        {
            get
            {
                if (!Present) return "未检测到电池（台式机或虚拟环境）";
                if (WearPercent <= 0) return "电池健康数据不足";
                if (WearPercent < 10) return "电池状态良好";
                if (WearPercent < 25) return "电池有轻微损耗";
                if (WearPercent < 40) return "电池损耗明显";
                return "电池损耗严重，建议更换";
            }
        }
    }

    public sealed class EventLogItem
    {
        public DateTime? TimeCreated { get; set; }
        public string Level { get; set; }
        public string Provider { get; set; }
        public int Id { get; set; }
        public string LogName { get; set; }
        public string Message { get; set; }
        public string TimeText { get { return TimeCreated.HasValue ? TimeCreated.Value.ToString("MM-dd HH:mm:ss") : ""; } }
    }

    public sealed class EnvVariable : ObservableObject
    {
        private string _value;

        public string Scope { get; set; }
        public string Name { get; set; }
        public string Value
        {
            get { return _value; }
            set { SetField(ref _value, value); }
        }
        public string Kind { get; set; }
        public bool IsExpandable { get; set; }
        public bool IsPath { get { return string.Equals(Name, "Path", StringComparison.OrdinalIgnoreCase); } }
    }

    public sealed class ContextMenuEntry
    {
        public string Scope { get; set; }
        public string Hive { get; set; }
        public string KeyPath { get; set; }
        public string Name { get; set; }
        public string Command { get; set; }
        public bool Enabled { get; set; }
        public bool IsAddon { get; set; }
        public string Clsid { get; set; }
        public string TypeText { get { return IsAddon ? "Shell 扩展" : "菜单项"; } }
        public string StatusText { get { return Enabled ? "已启用" : "已禁用"; } }
        public bool NeedsAdmin { get { return Hive == "HKLM"; } }
    }

    public sealed class BlockedApp
    {
        public string ExeName { get; set; }
        public string Debugger { get; set; }
        public bool Unrecoverable { get; set; }
    }

    public sealed class RestorePointItem
    {
        public int SequenceNumber { get; set; }
        public string Description { get; set; }
        public DateTime? CreationTime { get; set; }
        public string Type { get; set; }
        public string EventType { get; set; }
        public string TimeText { get { return CreationTime.HasValue ? CreationTime.Value.ToString("yyyy-MM-dd HH:mm:ss") : ""; } }
    }

    public sealed class ScheduledTaskItem
    {
        public string Name { get; set; }
        public string TaskPath { get; set; }
        public string State { get; set; }
        public string Author { get; set; }
        public string Description { get; set; }
        public string LastRun { get; set; }
        public string NextRun { get; set; }
        public bool Enabled { get { return !string.Equals(State, "Disabled", StringComparison.OrdinalIgnoreCase); } }
        public string FullName { get { return (TaskPath ?? "\\") + (Name ?? ""); } }
    }

    public sealed class AppxPackageItem
    {
        public string Name { get; set; }
        public string PackageFullName { get; set; }
        public string Publisher { get; set; }
        public string Version { get; set; }
        public string InstallLocation { get; set; }
        public bool IsProtected { get; set; }
    }

    public sealed class WindowsUpdateItem : ObservableObject
    {
        private bool _selected;

        public string Title { get; set; }
        public string Kb { get; set; }
        public long SizeBytes { get; set; }
        public string SizeText { get; set; }
        public bool Downloaded { get; set; }
        public string Severity { get; set; }
        public bool Selected
        {
            get { return _selected; }
            set { SetField(ref _selected, value); }
        }
    }

    public sealed class HotFixItem
    {
        public string HotFixID { get; set; }
        public string Description { get; set; }
        public string InstalledOn { get; set; }
        public string InstalledBy { get; set; }
    }

    public sealed class DefenderSnapshot
    {
        public bool AmServiceEnabled { get; set; }
        public bool AntivirusEnabled { get; set; }
        public bool RealTimeProtectionEnabled { get; set; }
        public bool IsTamperProtected { get; set; }
        public bool NetworkInspectionEnabled { get; set; }
        public bool BehaviorMonitorEnabled { get; set; }
        public string SignatureVersion { get; set; }
        public int SignatureAge { get; set; }
        public string QuickScanStart { get; set; }
        public string FullScanStart { get; set; }
        public string LastQuickScan { get; set; }
        public string LastFullScan { get; set; }
        public string Error { get; set; }

        public string RealtimeText { get { return RealTimeProtectionEnabled ? "实时保护已开启" : "实时保护未开启"; } }
        public string TamperText { get { return IsTamperProtected ? "防篡改已开启" : "防篡改未开启"; } }
        public string SignatureText
        {
            get
            {
                if (string.IsNullOrEmpty(SignatureVersion)) return "签名版本未知";
                return "签名 " + SignatureVersion + (SignatureAge > 0 ? "（" + SignatureAge + " 天前）" : "");
            }
        }
    }

    public sealed class PerformanceSnapshot
    {
        public long StandbyBytes { get; set; }
        public string StandbyText { get; set; }
        public double TimerResolutionMs { get; set; }
        public string TimerText { get; set; }
        public string PowerPlan { get; set; }
        public int ProcessorCount { get; set; }
        public string AffinityMask { get; set; }
    }

    public sealed class PowerPlanItem
    {
        public string Guid { get; set; }
        public string Name { get; set; }
        public bool IsActive { get; set; }
    }

    public sealed class BootEventItem
    {
        public string TimeText { get; set; }
        public long BootMs { get; set; }
        public string Detail { get; set; }
    }

    public sealed class WindowsFeatureItem
    {
        public string FeatureName { get; set; }
        public string State { get; set; }
    }

    public sealed class GamingTweak : ObservableObject
    {
        private bool _enabled;

        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public bool NeedsAdmin { get; set; }
        public bool NeedsReboot { get; set; }
        public bool Enabled
        {
            get { return _enabled; }
            set { SetField(ref _enabled, value); }
        }
    }

    public sealed class DiskInfoModel
    {
        public string Name { get; set; }
        public string Label { get; set; }
        public string FileSystem { get; set; }
        public long TotalBytes { get; set; }
        public long FreeBytes { get; set; }
        public double UsedPercent { get; set; }
        public string TotalText { get; set; }
        public string FreeText { get; set; }
        public string UsageText { get { return string.Format("{0:0.0}% 已用", UsedPercent); } }
    }

    public sealed class HealthIssue
    {
        public string Severity { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public string ActionKey { get; set; }
        public string ActionText { get; set; }
        public string SeverityText
        {
            get
            {
                if (Severity == "critical") return "严重";
                if (Severity == "warning") return "注意";
                return "提示";
            }
        }
    }

    public sealed class HealthSnapshot
    {
        public int Score { get; set; }
        public string ScoreText { get; set; }
        public string HostName { get; set; }
        public string OsName { get; set; }
        public string CpuName { get; set; }
        public double CpuLoad { get; set; }
        public string CpuText { get; set; }
        public double MemoryUsedPercent { get; set; }
        public string MemoryText { get; set; }
        public TimeSpan Uptime { get; set; }
        public string UptimeText { get; set; }
        public bool IsAdministrator { get; set; }
        public int StartupCount { get; set; }
        public int ServiceCount { get; set; }
        public int ProcessCount { get; set; }
        public bool PendingReboot { get; set; }
        public bool DefenderEnabled { get; set; }
        public string DefenderText { get; set; }
        public long TempBytes { get; set; }
        public string TempText { get; set; }
        public long RecycleBytes { get; set; }
        public string RecycleText { get; set; }
        public DateTime ScannedAt { get; set; }
        public SignatureReport Signature { get; set; }
        public string SignatureText { get; set; }
        public BatterySnapshot Battery { get; set; }
        public List<DiskInfoModel> Disks { get; set; }
        public List<HealthIssue> Issues { get; set; }

        public HealthSnapshot()
        {
            Disks = new List<DiskInfoModel>();
            Issues = new List<HealthIssue>();
        }
    }

    public sealed class SystemManagerSettings
    {
        public bool EnableDashboard { get; set; }
        public bool ShowUnsignedNotice { get; set; }
        public bool AutoDarkMode { get; set; }
        public string DarkStart { get; set; }
        public string DarkEnd { get; set; }
        public DateTime LastHealthCheck { get; set; }
        public bool CleanBrowserOnTuneUp { get; set; }
        public bool EmptyRecycleOnTuneUp { get; set; }

        public SystemManagerSettings()
        {
            EnableDashboard = true;
            ShowUnsignedNotice = true;
            DarkStart = "19:00";
            DarkEnd = "07:00";
        }
    }
}
