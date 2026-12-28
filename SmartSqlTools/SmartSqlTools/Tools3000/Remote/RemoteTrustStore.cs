using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 一台已经配对过的设备。指纹来自对端持久化的设备身份（SecureP2PTransport.LocalFingerprint），
    /// 跨会话稳定；预共享密钥用 DPAPI 加密后落盘，只有当前 Windows 用户能解开。
    /// </summary>
    public sealed class RemoteTrustEntry
    {
        public string Fingerprint { get; set; }
        public string Name { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }

        /// <summary>viewer = 本机主动去控制对端；host = 对端来控本机。</summary>
        public string Role { get; set; }

        public string Psk { get; set; }
        public DateTime LastSeenUtc { get; set; }

        public bool IsHostRole => string.Equals(Role, "host", StringComparison.OrdinalIgnoreCase);

        public string Display
        {
            get
            {
                var name = string.IsNullOrWhiteSpace(Name)
                    ? (string.IsNullOrWhiteSpace(Host) ? "未命名设备" : Host)
                    : Name;
                var fingerprint = string.IsNullOrEmpty(Fingerprint)
                    ? "--------"
                    : Fingerprint.Substring(0, Math.Min(8, Fingerprint.Length));
                var endpoint = IsHostRole
                    ? (string.IsNullOrWhiteSpace(Host) ? "?" : Host)
                    : (string.IsNullOrWhiteSpace(Host) ? "?" : Host) + ":" + (Port > 0 ? Port.ToString() : "?");
                return name + " · " + (IsHostRole ? "来控本机" : "本机去控") + " · " + endpoint + " · " + fingerprint;
            }
        }

        public RemoteTrustEntry Clone()
        {
            return new RemoteTrustEntry
            {
                Fingerprint = Fingerprint,
                Name = Name,
                Host = Host,
                Port = Port,
                Role = Role,
                Psk = Psk,
                LastSeenUtc = LastSeenUtc
            };
        }
    }

    /// <summary>
    /// 可信设备库（参考 Oink 的“配对一次，之后直接控制”）：
    /// 首次连接核对 6 位验证码后记住对端指纹与 PSK，下一次命中指纹即免审批直连。
    /// 文件位置：%APPDATA%\SmartSQL\RemoteTrust.json，原子写入并保留 .bak。
    /// </summary>
    public static class RemoteTrustStore
    {
        private static readonly object Sync = new object();
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SmartSqlTools.RemoteTrust.v1");
        private static List<RemoteTrustEntry> _entries = new List<RemoteTrustEntry>();
        private static bool _loaded;
        private const int MaxEntries = 64;

        public static string StorePath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SmartSQL",
                    "RemoteTrust.json");
            }
        }

        public static IReadOnlyList<RemoteTrustEntry> GetEntries()
        {
            EnsureLoaded();
            lock (Sync)
            {
                return _entries
                    .OrderByDescending(e => e.LastSeenUtc)
                    .Select(e => e.Clone())
                    .ToList();
            }
        }

        public static RemoteTrustEntry Find(string fingerprint, string role)
        {
            if (string.IsNullOrWhiteSpace(fingerprint))
            {
                return null;
            }
            EnsureLoaded();
            lock (Sync)
            {
                var entry = _entries.FirstOrDefault(e =>
                    string.Equals(e.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase) &&
                    SameRole(e.Role, role));
                return entry == null ? null : entry.Clone();
            }
        }

        public static bool IsTrusted(string fingerprint)
        {
            if (string.IsNullOrWhiteSpace(fingerprint))
            {
                return false;
            }
            EnsureLoaded();
            lock (Sync)
            {
                return _entries.Any(e => string.Equals(e.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase));
            }
        }

        public static RemoteTrustEntry FindByEndpoint(string host, int port)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                return null;
            }
            EnsureLoaded();
            lock (Sync)
            {
                var entry = _entries
                    .Where(e => !e.IsHostRole &&
                                e.Port == port &&
                                string.Equals((e.Host ?? string.Empty).Trim(), host.Trim(), StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(e => e.LastSeenUtc)
                    .FirstOrDefault();
                return entry == null ? null : entry.Clone();
            }
        }

        public static RemoteTrustEntry FindLatestViewerEntry()
        {
            EnsureLoaded();
            lock (Sync)
            {
                var entry = _entries
                    .Where(e => !e.IsHostRole && !string.IsNullOrWhiteSpace(e.Psk))
                    .OrderByDescending(e => e.LastSeenUtc)
                    .FirstOrDefault();
                return entry == null ? null : entry.Clone();
            }
        }

        public static RemoteTrustEntry Remember(string fingerprint, string name, string host, int port, string psk, string role)
        {
            if (string.IsNullOrWhiteSpace(fingerprint))
            {
                return null;
            }
            EnsureLoaded();
            lock (Sync)
            {
                role = NormalizeRole(role);
                var entry = _entries.FirstOrDefault(e =>
                    string.Equals(e.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase) &&
                    SameRole(e.Role, role));
                if (entry == null)
                {
                    entry = new RemoteTrustEntry { Fingerprint = fingerprint, Role = role };
                    _entries.Add(entry);
                }
                if (!string.IsNullOrWhiteSpace(name))
                {
                    entry.Name = name.Trim();
                }
                if (!string.IsNullOrWhiteSpace(host))
                {
                    entry.Host = host.Trim();
                }
                if (port >= 1024 && port <= 65535)
                {
                    entry.Port = port;
                }
                if (!string.IsNullOrWhiteSpace(psk))
                {
                    entry.Psk = psk;
                }
                entry.LastSeenUtc = DateTime.UtcNow;
                TrimLocked();
                SaveLocked();
                return entry.Clone();
            }
        }

        public static void Touch(string fingerprint, string role)
        {
            if (string.IsNullOrWhiteSpace(fingerprint))
            {
                return;
            }
            EnsureLoaded();
            lock (Sync)
            {
                var entry = _entries.FirstOrDefault(e =>
                    string.Equals(e.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase) &&
                    SameRole(e.Role, role));
                if (entry == null)
                {
                    return;
                }
                entry.LastSeenUtc = DateTime.UtcNow;
                SaveLocked();
            }
        }

        public static void Forget(RemoteTrustEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Fingerprint))
            {
                return;
            }
            EnsureLoaded();
            lock (Sync)
            {
                _entries.RemoveAll(e =>
                    string.Equals(e.Fingerprint, entry.Fingerprint, StringComparison.OrdinalIgnoreCase) &&
                    SameRole(e.Role, entry.Role));
                SaveLocked();
            }
        }

        private static bool SameRole(string left, string right)
        {
            return string.Equals(NormalizeRole(left), NormalizeRole(right), StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeRole(string role)
        {
            return string.Equals(role, "host", StringComparison.OrdinalIgnoreCase) ? "host" : "viewer";
        }

        private static void EnsureLoaded()
        {
            if (_loaded)
            {
                return;
            }
            lock (Sync)
            {
                if (_loaded)
                {
                    return;
                }
                _entries = new List<RemoteTrustEntry>();
                try
                {
                    if (File.Exists(StorePath))
                    {
                        var root = JObject.Parse(File.ReadAllText(StorePath, Encoding.UTF8));
                        var array = root["Entries"] as JArray;
                        if (array != null)
                        {
                            foreach (var token in array)
                            {
                                var item = token as JObject;
                                if (item == null)
                                {
                                    continue;
                                }
                                var fingerprint = (string)item["Fingerprint"];
                                if (string.IsNullOrWhiteSpace(fingerprint))
                                {
                                    continue;
                                }
                                var entry = new RemoteTrustEntry
                                {
                                    Fingerprint = fingerprint,
                                    Name = (string)item["Name"],
                                    Host = (string)item["Host"],
                                    Port = (int?)item["Port"] ?? 0,
                                    Role = NormalizeRole((string)item["Role"]),
                                    LastSeenUtc = ParseDate((string)item["LastSeenUtc"])
                                };
                                var protectedText = (string)item["PskProtected"];
                                if (!string.IsNullOrWhiteSpace(protectedText))
                                {
                                    try
                                    {
                                        var raw = ProtectedData.Unprotect(
                                            Convert.FromBase64String(protectedText),
                                            Entropy,
                                            DataProtectionScope.CurrentUser);
                                        entry.Psk = Encoding.UTF8.GetString(raw);
                                    }
                                    catch
                                    {
                                        // 换了 Windows 用户或凭据文件损坏：保留设备记录，但需要重新输入密钥。
                                        entry.Psk = null;
                                    }
                                }
                                _entries.Add(entry);
                            }
                        }
                    }
                }
                catch
                {
                }
                _loaded = true;
            }
        }

        private static DateTime ParseDate(string text)
        {
            DateTime parsed;
            if (!string.IsNullOrWhiteSpace(text) &&
                DateTime.TryParse(text, null, System.Globalization.DateTimeStyles.RoundtripKind, out parsed))
            {
                return parsed.ToUniversalTime();
            }
            return DateTime.MinValue;
        }

        private static void TrimLocked()
        {
            if (_entries.Count <= MaxEntries)
            {
                return;
            }
            var keep = _entries
                .OrderByDescending(e => e.LastSeenUtc)
                .Take(MaxEntries)
                .ToList();
            _entries.Clear();
            _entries.AddRange(keep);
        }

        private static void SaveLocked()
        {
            try
            {
                var array = new JArray();
                foreach (var entry in _entries.OrderByDescending(e => e.LastSeenUtc))
                {
                    var item = new JObject
                    {
                        ["Fingerprint"] = entry.Fingerprint,
                        ["Name"] = entry.Name,
                        ["Host"] = entry.Host,
                        ["Port"] = entry.Port,
                        ["Role"] = NormalizeRole(entry.Role),
                        ["LastSeenUtc"] = entry.LastSeenUtc.ToString("o")
                    };
                    if (!string.IsNullOrWhiteSpace(entry.Psk))
                    {
                        try
                        {
                            var raw = Encoding.UTF8.GetBytes(entry.Psk);
                            var protectedBytes = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
                            item["PskProtected"] = Convert.ToBase64String(protectedBytes);
                        }
                        catch
                        {
                        }
                    }
                    array.Add(item);
                }
                var root = new JObject
                {
                    ["Version"] = 1,
                    ["Entries"] = array
                };

                var folder = Path.GetDirectoryName(StorePath);
                if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                }
                var temp = StorePath + ".tmp";
                File.WriteAllText(temp, root.ToString(), new UTF8Encoding(false));
                if (File.Exists(StorePath))
                {
                    try
                    {
                        File.Replace(temp, StorePath, StorePath + ".bak", true);
                    }
                    catch
                    {
                        File.Copy(temp, StorePath, true);
                        File.Delete(temp);
                    }
                }
                else
                {
                    File.Move(temp, StorePath);
                }
            }
            catch
            {
            }
        }
    }
}
