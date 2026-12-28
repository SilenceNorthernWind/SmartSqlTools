using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using Newtonsoft.Json;

namespace SmartSqlTools.SystemManager
{
    /// <summary>
    /// Windows 自己对一个文件签名的结论（WinVerifyTrust）。
    /// 参考 SystemManager（MIT）的 WindowsTrust：先验内嵌签名，没有时再查 Windows 目录签名。
    /// </summary>
    public enum TrustResult
    {
        Trusted,
        NoSignature,
        Expired,
        NotTrusted
    }

    /// <summary>界面展示用的三态签名结论。</summary>
    public enum SignatureTrust
    {
        Verified,
        Unsigned,
        Invalid,
        Unknown
    }

    public sealed class SignatureReport
    {
        public string Path { get; set; }
        public SignatureTrust Trust { get; set; }
        public TrustResult WindowsResult { get; set; }
        public string SignerName { get; set; }
        public string Issuer { get; set; }
        public string Thumbprint { get; set; }
        public string SerialNumber { get; set; }
        public DateTime? NotBefore { get; set; }
        public DateTime? NotAfter { get; set; }
        public string Detail { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
        public bool IsMicrosoft { get; set; }
        public bool IsSigned { get { return Trust == SignatureTrust.Verified || Trust == SignatureTrust.Invalid; } }

        public string TrustText
        {
            get
            {
                switch (Trust)
                {
                    case SignatureTrust.Verified: return "已验证";
                    case SignatureTrust.Unsigned: return "未签名";
                    case SignatureTrust.Invalid: return "签名异常";
                    default: return "未知";
                }
            }
        }

        public string PublisherText
        {
            get { return string.IsNullOrWhiteSpace(SignerName) ? "未知发布者" : SignerName; }
        }
    }

    /// <summary>WinVerifyTrust 封装：不联网，只使用本机缓存。</summary>
    public static class WindowsTrust
    {
        private static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        private const uint WtdUiNone = 2;
        private const uint WtdRevokeNone = 0;
        private const uint WtdChoiceFile = 1;
        private const uint WtdChoiceCatalog = 2;
        private const uint WtdStateActionVerify = 1;
        private const uint WtdStateActionClose = 2;
        private const uint WtdSaferFlag = 0x100;
        private const uint WtdCacheOnlyUrlRetrieval = 0x1000;
        private const uint WtdRevocationCheckNone = 0x10;

        private const int TrustENoSignature = unchecked((int)0x800B0100);
        private const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);
        private const int TrustEProviderUnknown = unchecked((int)0x800B0001);
        private const int CertEExpired = unchecked((int)0x800B0101);

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustFileInfo
        {
            public uint cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustData
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustCatalogInfo
        {
            public uint cbStruct;
            public uint dwCatalogVersion;
            public IntPtr pcwszCatalogFilePath;
            public IntPtr pcwszMemberTag;
            public IntPtr pcwszMemberFilePath;
            public IntPtr hMemberFile;
            public IntPtr pbCalculatedFileHash;
            public uint cbCalculatedFileHash;
            public IntPtr pcCatalogContext;
            public IntPtr hCatAdmin;
        }

        private const int CatalogInfoSize = 4 + 260 * 2;
        private const int CatalogInfoPathOffset = 4;

        [DllImport("wintrust.dll")]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, IntPtr data);

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        private static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr subsystem,
            string hashAlgorithm, IntPtr policy, uint flags);

        [DllImport("wintrust.dll")]
        private static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);

        [DllImport("wintrust.dll")]
        private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, IntPtr file,
            ref uint hashSize, IntPtr hash, uint flags);

        [DllImport("wintrust.dll")]
        private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, IntPtr hash,
            uint hashSize, uint flags, IntPtr previous);

        [DllImport("wintrust.dll")]
        private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr catalog, uint flags);

        [DllImport("wintrust.dll")]
        private static extern bool CryptCATCatalogInfoFromContext(IntPtr catalog, IntPtr info, uint flags);

        public static TrustResult Verify(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return TrustResult.NoSignature;
            }

            var embedded = VerifyEmbedded(filePath);
            if (embedded != TrustResult.NoSignature)
            {
                return embedded;
            }

            return VerifyByCatalog(filePath);
        }

        private static TrustResult VerifyEmbedded(string filePath)
        {
            var path = Marshal.StringToHGlobalUni(filePath);
            var file = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustFileInfo)));
            var data = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustData)));
            try
            {
                var fileInfo = new WinTrustFileInfo
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustFileInfo)),
                    pcwszFilePath = path
                };
                Marshal.StructureToPtr(fileInfo, file, false);

                var dataInfo = new WinTrustData
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustData)),
                    dwUIChoice = WtdUiNone,
                    fdwRevocationChecks = WtdRevokeNone,
                    dwUnionChoice = WtdChoiceFile,
                    pFile = file,
                    dwStateAction = WtdStateActionVerify,
                    dwProvFlags = WtdSaferFlag | WtdCacheOnlyUrlRetrieval | WtdRevocationCheckNone
                };
                Marshal.StructureToPtr(dataInfo, data, false);

                var action = GenericVerifyV2;
                var hr = WinVerifyTrust(IntPtr.Zero, ref action, data);
                CloseState(data);
                return Classify(hr);
            }
            catch
            {
                return TrustResult.NoSignature;
            }
            finally
            {
                Marshal.FreeHGlobal(data);
                Marshal.FreeHGlobal(file);
                Marshal.FreeHGlobal(path);
            }
        }

        private static TrustResult VerifyByCatalog(string filePath)
        {
            IntPtr admin = IntPtr.Zero;
            FileStream file = null;
            var hash = IntPtr.Zero;
            var catalog = IntPtr.Zero;
            var info = IntPtr.Zero;
            try
            {
                if (!CryptCATAdminAcquireContext2(out admin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0))
                {
                    return TrustResult.NoSignature;
                }

                try { file = File.OpenRead(filePath); }
                catch { return TrustResult.NoSignature; }

                var handle = file.SafeFileHandle.DangerousGetHandle();
                uint size = 0;
                CryptCATAdminCalcHashFromFileHandle2(admin, handle, ref size, IntPtr.Zero, 0);
                if (size == 0) return TrustResult.NoSignature;

                hash = Marshal.AllocHGlobal((int)size);
                if (!CryptCATAdminCalcHashFromFileHandle2(admin, handle, ref size, hash, 0))
                {
                    return TrustResult.NoSignature;
                }

                catalog = CryptCATAdminEnumCatalogFromHash(admin, hash, size, 0, IntPtr.Zero);
                if (catalog == IntPtr.Zero) return TrustResult.NoSignature;

                info = Marshal.AllocHGlobal(CatalogInfoSize);
                Marshal.Copy(new byte[CatalogInfoSize], 0, info, CatalogInfoSize);
                Marshal.WriteInt32(info, 0, CatalogInfoSize);
                if (!CryptCATCatalogInfoFromContext(catalog, info, 0)) return TrustResult.NoSignature;

                var catalogPath = Marshal.PtrToStringUni(IntPtr.Add(info, CatalogInfoPathOffset));
                if (string.IsNullOrEmpty(catalogPath)) return TrustResult.NoSignature;

                return VerifyCatalogMember(catalogPath, HexTag(hash, size), filePath, hash, size, admin);
            }
            catch
            {
                return TrustResult.NoSignature;
            }
            finally
            {
                if (info != IntPtr.Zero) Marshal.FreeHGlobal(info);
                if (catalog != IntPtr.Zero) CryptCATAdminReleaseCatalogContext(admin, catalog, 0);
                if (hash != IntPtr.Zero) Marshal.FreeHGlobal(hash);
                if (file != null) file.Dispose();
                if (admin != IntPtr.Zero) CryptCATAdminReleaseContext(admin, 0);
            }
        }

        private static TrustResult VerifyCatalogMember(string catalogPath, string memberTag, string member,
            IntPtr hash, uint hashSize, IntPtr admin)
        {
            var pCatalog = Marshal.StringToHGlobalUni(catalogPath);
            var pTag = Marshal.StringToHGlobalUni(memberTag);
            var pMember = Marshal.StringToHGlobalUni(member);
            var catalogInfo = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustCatalogInfo)));
            var data = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustData)));
            try
            {
                var ci = new WinTrustCatalogInfo
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustCatalogInfo)),
                    pcwszCatalogFilePath = pCatalog,
                    pcwszMemberTag = pTag,
                    pcwszMemberFilePath = pMember,
                    pbCalculatedFileHash = hash,
                    cbCalculatedFileHash = hashSize,
                    hCatAdmin = admin
                };
                Marshal.StructureToPtr(ci, catalogInfo, false);

                var di = new WinTrustData
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustData)),
                    dwUIChoice = WtdUiNone,
                    fdwRevocationChecks = WtdRevokeNone,
                    dwUnionChoice = WtdChoiceCatalog,
                    pFile = catalogInfo,
                    dwStateAction = WtdStateActionVerify,
                    dwProvFlags = WtdSaferFlag | WtdCacheOnlyUrlRetrieval | WtdRevocationCheckNone
                };
                Marshal.StructureToPtr(di, data, false);

                var action = GenericVerifyV2;
                var hr = WinVerifyTrust(IntPtr.Zero, ref action, data);
                CloseState(data);
                return Classify(hr);
            }
            finally
            {
                Marshal.FreeHGlobal(data);
                Marshal.FreeHGlobal(catalogInfo);
                Marshal.FreeHGlobal(pMember);
                Marshal.FreeHGlobal(pTag);
                Marshal.FreeHGlobal(pCatalog);
            }
        }

        private static void CloseState(IntPtr data)
        {
            var closing = (WinTrustData)Marshal.PtrToStructure(data, typeof(WinTrustData));
            closing.dwStateAction = WtdStateActionClose;
            Marshal.StructureToPtr(closing, data, false);
            var action = GenericVerifyV2;
            WinVerifyTrust(IntPtr.Zero, ref action, data);
        }

        private static TrustResult Classify(int hr)
        {
            if (hr == 0) return TrustResult.Trusted;
            if (hr == TrustENoSignature || hr == TrustESubjectFormUnknown || hr == TrustEProviderUnknown)
            {
                return TrustResult.NoSignature;
            }
            if (hr == CertEExpired) return TrustResult.Expired;
            return TrustResult.NotTrusted;
        }

        private static string HexTag(IntPtr hash, uint size)
        {
            var bytes = new byte[size];
            Marshal.Copy(hash, bytes, 0, (int)size);
            return Hex(bytes);
        }

        internal static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("X2"));
            return sb.ToString();
        }
    }

    /// <summary>读取文件签名者，并给出一个非技术用户能看懂的结论。</summary>
    public static class SignatureInspector
    {
        private sealed class CacheEntry
        {
            public DateTime LastWriteUtc;
            public long Length;
            public SignatureReport Report;
        }

        private static readonly ConcurrentDictionary<string, CacheEntry> Cache =
            new ConcurrentDictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> MicrosoftSigners = new HashSet<string>(StringComparer.Ordinal)
        {
            "Microsoft Corporation", "Microsoft Windows", "Microsoft Windows Publisher"
        };

        public static SignatureReport Inspect(string path, bool computeHash = true)
        {
            var report = new SignatureReport
            {
                Path = path ?? string.Empty,
                Trust = SignatureTrust.Unknown,
                Detail = "没有可检查的文件路径。"
            };
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                report.Detail = "文件不存在，无法检查签名。";
                return report;
            }

            try
            {
                var info = new FileInfo(path);
                CacheEntry cached;
                if (Cache.TryGetValue(path, out cached) && cached.LastWriteUtc == info.LastWriteTimeUtc
                    && cached.Length == info.Length && (!computeHash || !string.IsNullOrEmpty(cached.Report.Sha256)))
                {
                    return cached.Report;
                }

                report.Size = info.Length;
                report.WindowsResult = WindowsTrust.Verify(path);
                report.Trust = Map(report.WindowsResult);

                X509Certificate2 cert = null;
                try
                {
                    using (var signer = X509Certificate.CreateFromSignedFile(path))
                    {
                        cert = new X509Certificate2(signer);
                    }
                }
                catch (CryptographicException)
                {
                    cert = null;
                }
                catch
                {
                    cert = null;
                }

                if (cert != null)
                {
                    report.SignerName = CommonName(cert.Subject);
                    report.Issuer = CommonName(cert.Issuer);
                    report.Thumbprint = cert.Thumbprint;
                    report.SerialNumber = cert.SerialNumber;
                    report.NotBefore = cert.NotBefore;
                    report.NotAfter = cert.NotAfter;
                    report.IsMicrosoft = MicrosoftSigners.Contains(report.SignerName ?? string.Empty);
                }

                if (computeHash)
                {
                    report.Sha256 = IntegrityService.HashFile(path);
                }

                report.Detail = Explain(report);
                if (cert != null) cert.Dispose();

                Cache[path] = new CacheEntry
                {
                    LastWriteUtc = info.LastWriteTimeUtc,
                    Length = info.Length,
                    Report = report
                };
                if (Cache.Count > 4000)
                {
                    Cache.Clear();
                }
                return report;
            }
            catch (Exception ex)
            {
                report.Trust = SignatureTrust.Unknown;
                report.Detail = "检查签名失败：" + ex.Message;
                return report;
            }
        }

        public static SignatureTrust Map(TrustResult result)
        {
            switch (result)
            {
                case TrustResult.Trusted: return SignatureTrust.Verified;
                case TrustResult.NoSignature: return SignatureTrust.Unsigned;
                case TrustResult.Expired:
                case TrustResult.NotTrusted: return SignatureTrust.Invalid;
                default: return SignatureTrust.Unknown;
            }
        }

        private static string Explain(SignatureReport report)
        {
            switch (report.WindowsResult)
            {
                case TrustResult.NoSignature:
                    return "这个文件没有数字签名，Windows 无法确认发布者。小型工具和本项目自己的构建通常都没有签名，"
                        + "这不等于病毒，只表示没有可核对的发布者身份。";
                case TrustResult.Expired:
                    return string.IsNullOrWhiteSpace(report.SignerName)
                        ? "签名证书已过期，且没有可回退的时间戳，因此签名无法再确认。"
                        : "文件声称来自 " + report.SignerName + "，但签名证书已过期且没有可回退的时间戳；"
                          + "这在旧程序中很常见，不代表文件一定有问题。";
                case TrustResult.NotTrusted:
                    return string.IsNullOrWhiteSpace(report.SignerName)
                        ? "文件带有签名，但 Windows 不信任它，值得进一步确认来源。"
                        : "文件声称来自 " + report.SignerName + "，但 Windows 不信任该签名，值得进一步确认来源。";
                default:
                    return string.IsNullOrWhiteSpace(report.SignerName)
                        ? "Windows 可以确认文件已签名，且签名后没有被修改。"
                        : "Windows 可以确认这个文件确实来自 " + report.SignerName + "，且签名后没有被修改。";
            }
        }

        public static string CommonName(string subject)
        {
            if (string.IsNullOrWhiteSpace(subject)) return string.Empty;
            const string marker = "CN=";
            var at = subject.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return subject.Trim();
            var rest = subject.Substring(at + marker.Length).TrimStart();
            if (rest.StartsWith("\""))
            {
                var close = rest.IndexOf('"', 1);
                return close > 1 ? rest.Substring(1, close - 1) : rest.Substring(1).Trim();
            }
            var comma = rest.IndexOf(',');
            return (comma >= 0 ? rest.Substring(0, comma) : rest).Trim();
        }
    }

    public sealed class UpdateTrustPolicy
    {
        public string ExpectedPublisher { get; set; }
        public string ExpectedThumbprint { get; set; }
        public string ExpectedSha256 { get; set; }
        public bool RequireSignature { get; set; }
        public bool AllowUnsignedWithHash { get; set; }

        public UpdateTrustPolicy()
        {
            AllowUnsignedWithHash = true;
        }
    }

    public sealed class UpdateVerificationResult
    {
        public bool Accepted { get; set; }
        public string Reason { get; set; }
        public SignatureReport Signature { get; set; }
        public string Sha256 { get; set; }
        public bool HashMatched { get; set; }
        public bool PublisherMatched { get; set; }
    }

    public sealed class IntegrityFile
    {
        public string RelativePath { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; }
    }

    public sealed class IntegrityManifest
    {
        public string Root { get; set; }
        public DateTime GeneratedUtc { get; set; }
        public string Product { get; set; }
        public string Version { get; set; }
        public List<IntegrityFile> Files { get; set; }

        public IntegrityManifest()
        {
            Files = new List<IntegrityFile>();
        }
    }

    public sealed class IntegrityDiff
    {
        public bool IsMatch { get; set; }
        public int Checked { get; set; }
        public List<string> Missing { get; set; }
        public List<string> Changed { get; set; }
        public List<string> Extra { get; set; }

        public IntegrityDiff()
        {
            Missing = new List<string>();
            Changed = new List<string>();
            Extra = new List<string>();
        }

        public string Summary
        {
            get
            {
                if (IsMatch) return "清单一致，共校验 " + Checked + " 个文件。";
                return "清单不一致：缺失 " + Missing.Count + "，变化 " + Changed.Count + "，新增 " + Extra.Count + "。";
            }
        }
    }

    public sealed class SelfIntegrityReport
    {
        public string ExePath { get; set; }
        public string FileVersion { get; set; }
        public string ProductVersion { get; set; }
        public string Company { get; set; }
        public string MachineName { get; set; }
        public string UserName { get; set; }
        public bool IsAdministrator { get; set; }
        public string OSVersion { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
        public DateTime CheckedAt { get; set; }
        public SignatureReport Signature { get; set; }
        public string ManifestStatus { get; set; }
        public bool ManifestExists { get; set; }
    }

    /// <summary>
    /// 完整性中心：自身哈希、侧车 SHA-256、发布清单、签名者固定、更新包校验。
    /// 这是对“没有代码签名证书”的补偿：签名能用就用，不能用时至少让用户核对哈希与来源。
    /// </summary>
    public static class IntegrityService
    {
        public static string DataDirectory
        {
            get
            {
                var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(root))
                {
                    root = Environment.GetEnvironmentVariable("APPDATA");
                }
                if (string.IsNullOrEmpty(root))
                {
                    root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                }
                if (string.IsNullOrEmpty(root))
                {
                    root = AppDomain.CurrentDomain.BaseDirectory;
                }
                var dir = Path.Combine(root, "SmartSQL", "SystemManager");
                try
                {
                    Directory.CreateDirectory(dir);
                    return dir;
                }
                catch
                {
                }
                var fallback = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SmartSQL", "SystemManager");
                try
                {
                    Directory.CreateDirectory(fallback);
                    return fallback;
                }
                catch
                {
                }
                var temp = Path.Combine(Path.GetTempPath(), "SmartSQL", "SystemManager");
                try
                {
                    Directory.CreateDirectory(temp);
                }
                catch
                {
                }
                return temp;
            }
        }

        public static string TrustPolicyPath
        {
            get { return Path.Combine(DataDirectory, "TrustPolicy.json"); }
        }

        public static string ManifestPath(string folder)
        {
            return Path.Combine(folder ?? AppDomain.CurrentDomain.BaseDirectory, "SystemManagerIntegrity.json");
        }

        public static string HashFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return string.Empty;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 1024 * 1024, FileOptions.SequentialScan))
                using (var sha = SHA256.Create())
                {
                    return WindowsTrust.Hex(sha.ComputeHash(stream));
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        public static SelfIntegrityReport InspectSelf()
        {
            var path = Process.GetCurrentProcess().MainModule != null
                ? Process.GetCurrentProcess().MainModule.FileName
                : AppDomain.CurrentDomain.BaseDirectory + "SmartSqlTools.exe";
            var report = new SelfIntegrityReport
            {
                ExePath = path,
                CheckedAt = DateTime.Now,
                MachineName = Environment.MachineName,
                UserName = Environment.UserName,
                IsAdministrator = IsAdministrator(),
                OSVersion = Environment.OSVersion.VersionString,
                Signature = SignatureInspector.Inspect(path)
            };
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                report.FileVersion = info.FileVersion;
                report.ProductVersion = info.ProductVersion;
                report.Company = info.CompanyName;
                var fi = new FileInfo(path);
                report.Size = fi.Length;
            }
            catch
            {
            }
            report.Sha256 = report.Signature != null && !string.IsNullOrEmpty(report.Signature.Sha256)
                ? report.Signature.Sha256
                : HashFile(path);

            var manifest = ManifestPath(AppDomain.CurrentDomain.BaseDirectory);
            report.ManifestExists = File.Exists(manifest);
            if (report.ManifestExists)
            {
                var diff = VerifyManifest(AppDomain.CurrentDomain.BaseDirectory, manifest);
                report.ManifestStatus = diff.Summary;
            }
            else
            {
                report.ManifestStatus = "未找到 SystemManagerIntegrity.json，可点击“生成完整性清单”。";
            }
            return report;
        }

        public static bool IsAdministrator()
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

        public static string WriteSha256Sidecar(string file)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
            {
                throw new FileNotFoundException("文件不存在", file);
            }
            var hash = HashFile(file);
            var sidecar = file + ".sha256";
            File.WriteAllText(sidecar, hash + "  " + Path.GetFileName(file) + Environment.NewLine, new UTF8Encoding(false));
            return sidecar;
        }

        public static UpdateVerificationResult VerifySidecar(string file, string sidecar)
        {
            var result = new UpdateVerificationResult { Signature = SignatureInspector.Inspect(file) };
            result.Sha256 = result.Signature.Sha256;
            if (string.IsNullOrWhiteSpace(sidecar) || !File.Exists(sidecar))
            {
                result.Reason = "校验文件不存在。";
                return result;
            }
            var text = File.ReadAllText(sidecar).Trim();
            var expected = ExtractHash(text);
            if (string.IsNullOrEmpty(expected))
            {
                result.Reason = "校验文件中没有可识别的 SHA-256。";
                return result;
            }
            result.HashMatched = string.Equals(expected, result.Sha256, StringComparison.OrdinalIgnoreCase);
            result.Accepted = result.HashMatched;
            result.Reason = result.HashMatched
                ? "SHA-256 与校验文件一致。"
                : "SHA-256 不一致：文件可能损坏或被替换。";
            return result;
        }

        public static UpdateVerificationResult VerifyExpectedHash(string file, string expectedSha256)
        {
            var result = new UpdateVerificationResult { Signature = SignatureInspector.Inspect(file) };
            result.Sha256 = result.Signature.Sha256;
            var expected = ExtractHash(expectedSha256);
            if (string.IsNullOrEmpty(expected))
            {
                result.Reason = "没有提供有效的 SHA-256。";
                return result;
            }
            result.HashMatched = string.Equals(expected, result.Sha256, StringComparison.OrdinalIgnoreCase);
            result.Accepted = result.HashMatched;
            result.Reason = result.HashMatched ? "SHA-256 匹配。" : "SHA-256 不匹配。";
            return result;
        }

        public static UpdateVerificationResult VerifyUpdate(string file, UpdateTrustPolicy policy)
        {
            policy = policy ?? new UpdateTrustPolicy();
            var signature = SignatureInspector.Inspect(file);
            var result = new UpdateVerificationResult
            {
                Signature = signature,
                Sha256 = signature.Sha256
            };

            if (!File.Exists(file))
            {
                result.Reason = "更新文件不存在。";
                return result;
            }

            var expectedHash = ExtractHash(policy.ExpectedSha256);
            if (!string.IsNullOrEmpty(expectedHash))
            {
                result.HashMatched = string.Equals(expectedHash, signature.Sha256, StringComparison.OrdinalIgnoreCase);
                if (!result.HashMatched)
                {
                    result.Reason = "SHA-256 不匹配，已拒绝。";
                    return result;
                }
            }

            if (policy.RequireSignature && signature.Trust != SignatureTrust.Verified)
            {
                result.Reason = "要求有效签名，但 Windows 给出的结论是“" + signature.TrustText + "”。";
                return result;
            }

            if (!string.IsNullOrWhiteSpace(policy.ExpectedPublisher))
            {
                var actual = signature.SignerName ?? string.Empty;
                result.PublisherMatched = actual.IndexOf(policy.ExpectedPublisher.Trim(),
                    StringComparison.OrdinalIgnoreCase) >= 0;
                if (!result.PublisherMatched || signature.Trust != SignatureTrust.Verified)
                {
                    result.Reason = "发布者不匹配或签名不可信：期望“" + policy.ExpectedPublisher
                        + "”，实际“" + signature.PublisherText + "”。";
                    return result;
                }
            }

            if (!string.IsNullOrWhiteSpace(policy.ExpectedThumbprint))
            {
                var expected = policy.ExpectedThumbprint.Replace(" ", string.Empty);
                var actual = (signature.Thumbprint ?? string.Empty).Replace(" ", string.Empty);
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                {
                    result.Reason = "签名证书指纹不匹配，已拒绝。";
                    return result;
                }
            }

            if (string.IsNullOrEmpty(expectedHash) && string.IsNullOrWhiteSpace(policy.ExpectedPublisher)
                && string.IsNullOrWhiteSpace(policy.ExpectedThumbprint))
            {
                result.Reason = "没有配置任何校验基准（哈希、发布者或指纹），无法证明文件来源。";
                return result;
            }

            if (signature.Trust == SignatureTrust.Verified)
            {
                result.Accepted = true;
                result.Reason = "签名可信" + (result.HashMatched ? "，SHA-256 也匹配。" : "。");
                return result;
            }

            if (signature.Trust == SignatureTrust.Unsigned && policy.AllowUnsignedWithHash && result.HashMatched)
            {
                result.Accepted = true;
                result.Reason = "文件未签名，但 SHA-256 与已配置的基准匹配；请确认哈希来自可信渠道。";
                return result;
            }

            result.Reason = "签名状态为“" + signature.TrustText + "”，且不满足未签名+哈希的回退条件。";
            return result;
        }

        public static string ExtractHash(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var trimmed = text.Trim();
            if (trimmed.Length >= 64)
            {
                var candidate = new string(trimmed.Take(64).ToArray());
                if (candidate.All(Uri.IsHexDigit)) return candidate.ToUpperInvariant();
            }
            foreach (var token in trimmed.Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Length == 64 && token.All(Uri.IsHexDigit)) return token.ToUpperInvariant();
                if (token.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
                {
                    var value = token.Substring(7);
                    if (value.Length == 64 && value.All(Uri.IsHexDigit)) return value.ToUpperInvariant();
                }
            }
            return string.Empty;
        }

        public static UpdateTrustPolicy LoadPolicy()
        {
            try
            {
                if (File.Exists(TrustPolicyPath))
                {
                    return JsonConvert.DeserializeObject<UpdateTrustPolicy>(File.ReadAllText(TrustPolicyPath))
                        ?? new UpdateTrustPolicy();
                }
            }
            catch
            {
            }
            return new UpdateTrustPolicy();
        }

        public static void SavePolicy(UpdateTrustPolicy policy)
        {
            var json = JsonConvert.SerializeObject(policy ?? new UpdateTrustPolicy(), Formatting.Indented);
            WriteAtomic(TrustPolicyPath, json);
        }

        public static IntegrityManifest GenerateManifest(string folder)
        {
            folder = Path.GetFullPath(folder ?? AppDomain.CurrentDomain.BaseDirectory);
            var manifest = new IntegrityManifest
            {
                Root = folder,
                GeneratedUtc = DateTime.UtcNow,
                Product = "SmartSqlTools",
                Version = typeof(IntegrityService).Assembly.GetName().Version.ToString()
            };
            foreach (var file in EnumerateManifestFiles(folder))
            {
                var info = new FileInfo(file);
                manifest.Files.Add(new IntegrityFile
                {
                    RelativePath = GetRelative(folder, file),
                    Size = info.Length,
                    Sha256 = HashFile(file)
                });
            }
            return manifest;
        }

        public static string SaveManifest(string folder)
        {
            var manifest = GenerateManifest(folder);
            var path = ManifestPath(folder);
            WriteAtomic(path, JsonConvert.SerializeObject(manifest, Formatting.Indented));
            return path;
        }

        public static IntegrityDiff VerifyManifest(string folder, string manifestPath)
        {
            var diff = new IntegrityDiff();
            IntegrityManifest manifest;
            try
            {
                manifest = JsonConvert.DeserializeObject<IntegrityManifest>(File.ReadAllText(manifestPath));
            }
            catch (Exception ex)
            {
                diff.IsMatch = false;
                diff.Changed.Add("清单无法读取：" + ex.Message);
                return diff;
            }
            if (manifest == null || manifest.Files == null)
            {
                diff.IsMatch = false;
                diff.Changed.Add("清单为空。");
                return diff;
            }

            folder = Path.GetFullPath(folder ?? AppDomain.CurrentDomain.BaseDirectory);
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in manifest.Files)
            {
                known.Add(item.RelativePath);
                var full = Path.Combine(folder, item.RelativePath);
                if (!File.Exists(full))
                {
                    diff.Missing.Add(item.RelativePath);
                    continue;
                }
                var info = new FileInfo(full);
                if (info.Length != item.Size || !string.Equals(HashFile(full), item.Sha256,
                    StringComparison.OrdinalIgnoreCase))
                {
                    diff.Changed.Add(item.RelativePath);
                }
                diff.Checked++;
            }

            foreach (var file in EnumerateManifestFiles(folder))
            {
                var rel = GetRelative(folder, file);
                if (!known.Contains(rel)) diff.Extra.Add(rel);
            }
            diff.IsMatch = diff.Missing.Count == 0 && diff.Changed.Count == 0;
            return diff;
        }

        private static IEnumerable<string> EnumerateManifestFiles(string folder)
        {
            var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".exe", ".dll", ".config", ".json", ".xml", ".pdb", ".dat", ".pak"
            };
            var count = 0;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                var rel = GetRelative(folder, file);
                if (rel.StartsWith("logs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    || rel.StartsWith("data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!extensions.Contains(Path.GetExtension(file))) continue;
                yield return file;
                if (++count >= 5000) yield break;
            }
        }

        private static string GetRelative(string root, string file)
        {
            var rootUri = new Uri(AppendSlash(Path.GetFullPath(root)));
            var fileUri = new Uri(Path.GetFullPath(file));
            return Uri.UnescapeDataString(rootUri.MakeRelativeUri(fileUri).ToString())
                .Replace('/', Path.DirectorySeparatorChar);
        }

        private static string AppendSlash(string path)
        {
            return path.EndsWith(Path.DirectorySeparatorChar.ToString()) ? path : path + Path.DirectorySeparatorChar;
        }

        /// <summary>
        /// 生成“自签名代码”脚本，只写文件，不执行、不安装证书。
        /// 自签名只能用于内部测试，陌生电脑不会自动信任。
        /// </summary>
        public static string WriteCodeSigningScript(string exePath)
        {
            var target = string.IsNullOrWhiteSpace(exePath)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SmartSqlTools.exe")
                : exePath;
            var safe = target.Replace("'", "''");
            var script = "# SmartSqlTools 自签名脚本（内部测试用，不会让其他电脑自动信任）" + Environment.NewLine
                + "# 以管理员身份运行 PowerShell，然后执行本脚本。" + Environment.NewLine
                + "$ErrorActionPreference = 'Stop'" + Environment.NewLine
                + "$exe = '" + safe + "'" + Environment.NewLine
                + "if (-not (Test-Path -LiteralPath $exe)) { throw '找不到文件：' + $exe }" + Environment.NewLine
                + "$subject = 'CN=SmartSqlTools Self-Signed (Internal Only)'" + Environment.NewLine
                + "$cert = Get-ChildItem Cert:\\CurrentUser\\My | Where-Object { $_.Subject -eq $subject } | Select-Object -First 1" + Environment.NewLine
                + "if (-not $cert) {" + Environment.NewLine
                + "    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation Cert:\\CurrentUser\\My -NotAfter (Get-Date).AddYears(3)" + Environment.NewLine
                + "}" + Environment.NewLine
                + "Write-Host '使用证书：' $cert.Thumbprint" + Environment.NewLine
                + "Set-AuthenticodeSignature -LiteralPath $exe -Certificate $cert -TimestampServer 'http://timestamp.digicert.com' -HashAlgorithm SHA256" + Environment.NewLine
                + "Write-Host '完成。本机可用 Get-AuthenticodeSignature 检查；其他电脑仍需手动信任证书。'" + Environment.NewLine
                + "Write-Host '如需分发，请购买受信任的代码签名证书。'" + Environment.NewLine;
            var path = Path.Combine(DataDirectory, "sign-smartsqltools.ps1");
            WriteAtomic(path, script, true);
            return path;
        }

        private static void WriteAtomic(string path, string text, bool bom = false)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(bom));
            if (File.Exists(path))
            {
                var bak = path + ".bak";
                try
                {
                    File.Replace(tmp, path, bak, true);
                    if (File.Exists(bak)) File.Delete(bak);
                    return;
                }
                catch
                {
                }
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
    }
}
