using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 配对审批信息：两端显示相同验证码，用户核对后决定是否放行。
    /// </summary>
    public sealed class RemoteApprovalInfo
    {
        public string VerificationCode { get; set; }
        public string RemoteFingerprint { get; set; }
        public string Cipher { get; set; }
        public string Role { get; set; }
        public string Peer { get; set; }

        /// <summary>审批窗口里的“记住此设备”，默认记住；配对成功后会写入可信设备库。</summary>
        public bool Remember { get; set; } = true;
    }

    /// <summary>
    /// P2P 安全传输：裸 TCP 之上先做 PSK + SslStream(TLS 1.2)；
    /// SChannel 不可用时自动降级为 PSK 派生的 AES-256-CBC 帧加密（仍然有 HMAC 与身份校验）。
    /// 首次配对双方交换 RSA 公钥指纹与 TLS 证书指纹，并据此生成 6 位验证码。
    /// </summary>
    public sealed class SecureP2PTransport : IDisposable
    {
        private static readonly byte[] HelloMagic = { (byte)'S', (byte)'P', (byte)'2', (byte)'P' };
        private const byte HelloVersion = 1;
        private const int HelloLength = 8;

        private readonly TcpClient _tcp;
        private readonly Stream _stream;

        private SecureP2PTransport(TcpClient tcp, Stream stream, bool tls, string cipher,
            string fingerprint, string remoteFingerprint, string code, byte[] keyMaterial)
        {
            _tcp = tcp;
            _stream = stream;
            IsTls = tls;
            Cipher = cipher;
            LocalFingerprint = fingerprint;
            RemoteFingerprint = remoteFingerprint;
            VerificationCode = code;
            KeyMaterial = keyMaterial;
        }

        public bool IsTls { get; }

        public string Cipher { get; }

        public string LocalFingerprint { get; }

        /// <summary>本机持久化设备身份指纹，可信设备库用它识别“同一台电脑”。</summary>
        public static string LocalDeviceFingerprint => Identity.LoadOrCreate().Fingerprint;

        public string RemoteFingerprint { get; }

        /// <summary>6 位数字验证码，两端应完全一致。</summary>
        public string VerificationCode { get; }

        internal byte[] KeyMaterial { get; }

        public Stream Stream => _stream;

        /// <summary>
        /// 建连失败触发 TLS 降级时给出说明，便于 UI 显示。
        /// </summary>
        public static event Action<string> Diagnostic;

        #region 客户端

        public static SecureP2PTransport Connect(string host, int port, string psk, TimeSpan timeout)
        {
            Exception tlsError = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var useTls = attempt == 0;
                var tcp = new TcpClient();
                try
                {
                    tcp.NoDelay = true;
                    tcp.Connect(host, port);
                    tcp.ReceiveTimeout = (int)Math.Max(3000, timeout.TotalMilliseconds);
                    tcp.SendTimeout = (int)Math.Max(3000, timeout.TotalMilliseconds);

                    var raw = tcp.GetStream();
                    WriteHello(raw, useTls);

                    Stream stream = raw;
                    if (useTls)
                    {
                        try
                        {
                            var ssl = new SslStream(raw, false, (s, cert, chain, errors) => true);
                            ssl.AuthenticateAsClient("SmartSqlTools", null, SslProtocols.Tls12, false);
                            stream = ssl;
                        }
                        catch (Exception ex)
                        {
                            tcp.Close();
                            tlsError = ex;
                            Diagnostic?.Invoke("TLS 不可用，尝试 PSK-AES 加密通道：" + ex.Message);
                            continue;
                        }
                    }

                    return PairAsClient(tcp, stream, psk, useTls, timeout);
                }
                catch (Exception ex) when (attempt == 0 && !IsAuthenticationFailure(ex))
                {
                    // 服务端 TLS 握手失败时，客户端 SChannel 有时会“假成功”，
                    // 随后读不到配对数据；这种情况允许降级为 PSK-AES 再试一次。
                    try
                    {
                        tcp.Close();
                    }
                    catch
                    {
                    }
                    tlsError = tlsError ?? ex;
                    Diagnostic?.Invoke("TLS 不可用，尝试 PSK-AES 加密通道：" + ex.Message);
                }
                catch (Exception)
                {
                    try
                    {
                        tcp.Close();
                    }
                    catch
                    {
                    }
                    throw;
                }
            }
            throw new AuthenticationException("无法建立加密连接", tlsError);
        }

        private static SecureP2PTransport PairAsClient(TcpClient tcp, Stream stream, string psk, bool tls, TimeSpan timeout)
        {
            try
            {
                var serverNonce = new byte[16];
                if (!ReadExact(stream, serverNonce, serverNonce.Length))
                {
                    throw new AuthenticationException("配对失败：未收到服务端随机数");
                }
                var certFingerprint = ReadSizedString(stream);
                var serverPublic = ReadSizedBytes(stream);

                var identity = Identity.LoadOrCreate();
                var clientNonce = RandomBytes(16);
                var proof = ComputeProof(psk, serverNonce, clientNonce, serverPublic, identity.PublicBlob, certFingerprint);

                WriteBytes(stream, clientNonce);
                WriteSizedBytes(stream, identity.PublicBlob);
                WriteBytes(stream, proof);
                stream.Flush();

                var serverProof = new byte[32];
                if (!ReadExact(stream, serverProof, serverProof.Length))
                {
                    throw new AuthenticationException("配对失败：未收到服务端校验码");
                }
                var expected = ComputeProof(psk, clientNonce, serverNonce, identity.PublicBlob, serverPublic, certFingerprint);
                if (!RemoteFrameCodec.FixedTimeEquals(expected, serverProof))
                {
                    throw new AuthenticationException("配对失败：服务端身份校验不通过（预共享密钥可能不一致）");
                }

                if (tls)
                {
                    var ssl = stream as SslStream;
                    var remote = ssl?.RemoteCertificate;
                    if (remote == null && string.IsNullOrEmpty(certFingerprint))
                    {
                        throw new AuthenticationException("配对失败：缺少服务端证书指纹");
                    }
                    if (remote != null)
                    {
                        var actual = CertificateFingerprint(remote);
                        if (!string.Equals(actual, certFingerprint, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new AuthenticationException("配对失败：TLS 证书指纹与配对信息不一致");
                        }
                    }
                }

                var keyMaterial = DeriveKeyMaterial(psk, serverNonce, clientNonce, serverPublic, identity.PublicBlob, certFingerprint);
                var code = BuildVerificationCode(keyMaterial);
                var cipher = tls ? "TLS 1.2 + HMAC-SHA256" : "PSK-AES-256-CBC + HMAC-SHA256";
                ResetTimeout(tcp);
                return new SecureP2PTransport(tcp, stream, tls, cipher, identity.Fingerprint, FingerprintOf(serverPublic), code, keyMaterial);
            }
            catch
            {
                try
                {
                    tcp.Close();
                }
                catch
                {
                }
                throw;
            }
        }

        #endregion

        #region 服务端

        public static SecureP2PTransport Accept(TcpClient tcp, string psk, TimeSpan timeout)
        {
            try
            {
                tcp.NoDelay = true;
                tcp.ReceiveTimeout = (int)Math.Max(3000, timeout.TotalMilliseconds);
                tcp.SendTimeout = (int)Math.Max(3000, timeout.TotalMilliseconds);

                var raw = tcp.GetStream();
                bool useTls;
                ReadHello(raw, out useTls);

                Stream stream = raw;
                string certFingerprint = string.Empty;
                if (useTls)
                {
                    X509Certificate2 certificate;
                    try
                    {
                        certificate = RemoteCertificate.Get();
                    }
                    catch (Exception ex)
                    {
                        throw new TlsUnavailableException("无法创建 TLS 证书", ex);
                    }
                    var ssl = new SslStream(raw, false);
                    try
                    {
                        ssl.AuthenticateAsServer(certificate, false, SslProtocols.Tls12, false);
                    }
                    catch (Exception ex)
                    {
                        throw new TlsUnavailableException("TLS 服务端握手失败", ex);
                    }
                    stream = ssl;
                    certFingerprint = CertificateFingerprint(certificate);
                }

                var identity = Identity.LoadOrCreate();
                var serverNonce = RandomBytes(16);
                WriteBytes(stream, serverNonce);
                WriteSizedString(stream, certFingerprint);
                WriteSizedBytes(stream, identity.PublicBlob);

                var clientNonce = new byte[16];
                if (!ReadExact(stream, clientNonce, clientNonce.Length))
                {
                    throw new AuthenticationException("配对失败：未收到客户端随机数");
                }
                var clientPublic = ReadSizedBytes(stream);
                var proof = new byte[32];
                if (!ReadExact(stream, proof, proof.Length))
                {
                    throw new AuthenticationException("配对失败：未收到客户端校验码");
                }
                var expected = ComputeProof(psk, serverNonce, clientNonce, identity.PublicBlob, clientPublic, certFingerprint);
                if (!RemoteFrameCodec.FixedTimeEquals(expected, proof))
                {
                    throw new AuthenticationException("配对失败：预共享密钥不一致");
                }

                var serverProof = ComputeProof(psk, clientNonce, serverNonce, clientPublic, identity.PublicBlob, certFingerprint);
                WriteBytes(stream, serverProof);
                stream.Flush();

                var keyMaterial = DeriveKeyMaterial(psk, serverNonce, clientNonce, identity.PublicBlob, clientPublic, certFingerprint);
                var code = BuildVerificationCode(keyMaterial);
                var cipher = useTls ? "TLS 1.2 + HMAC-SHA256" : "PSK-AES-256-CBC + HMAC-SHA256";
                ResetTimeout(tcp);
                return new SecureP2PTransport(tcp, stream, useTls, cipher, identity.Fingerprint, FingerprintOf(clientPublic), code, keyMaterial);
            }
            catch
            {
                try
                {
                    tcp.Close();
                }
                catch
                {
                }
                throw;
            }
        }

        #endregion

        public RemoteChannel CreateChannel()
        {
            return new RemoteChannel(_stream, new RemoteFrameCodec(KeyMaterial, !IsTls), this);
        }

        public void Dispose()
        {
            try
            {
                _stream?.Dispose();
            }
            catch
            {
            }
            try
            {
                _tcp?.Close();
            }
            catch
            {
            }
        }

        #region 握手细节

        private sealed class TlsUnavailableException : Exception
        {
            public TlsUnavailableException(string message, Exception inner) : base(message, inner)
            {
            }
        }

        private sealed class Identity
        {
            private static readonly object CacheSync = new object();
            private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SmartSqlTools.RemoteIdentity.v1");
            private static Identity _cached;

            public byte[] PublicBlob { get; private set; }
            public string Fingerprint { get; private set; }

            /// <summary>
            /// 设备身份持久化：首次生成后保存到 %APPDATA%\SmartSQL\RemoteIdentity.bin（DPAPI 当前用户），
            /// 之后每次连接复用同一指纹，可信设备库才能在多次会话之间匹配。
            /// </summary>
            public static Identity LoadOrCreate()
            {
                lock (CacheSync)
                {
                    if (_cached != null)
                    {
                        return _cached;
                    }
                    var blob = TryLoad();
                    if (blob == null || blob.Length < 64)
                    {
                        using (var rsa = new RSACryptoServiceProvider(2048))
                        {
                            rsa.PersistKeyInCsp = false;
                            blob = EncodePublicKey(rsa.ExportParameters(false));
                        }
                        TrySave(blob);
                    }
                    _cached = new Identity { PublicBlob = blob, Fingerprint = FingerprintOf(blob) };
                    return _cached;
                }
            }

            private static string IdentityPath
            {
                get
                {
                    return Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "SmartSQL",
                        "RemoteIdentity.bin");
                }
            }

            private static byte[] TryLoad()
            {
                try
                {
                    if (!File.Exists(IdentityPath))
                    {
                        return null;
                    }
                    var protectedBytes = File.ReadAllBytes(IdentityPath);
                    return ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                }
                catch
                {
                    return null;
                }
            }

            private static void TrySave(byte[] blob)
            {
                try
                {
                    var folder = Path.GetDirectoryName(IdentityPath);
                    if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
                    {
                        Directory.CreateDirectory(folder);
                    }
                    var protectedBytes = ProtectedData.Protect(blob, Entropy, DataProtectionScope.CurrentUser);
                    File.WriteAllBytes(IdentityPath, protectedBytes);
                }
                catch
                {
                }
            }
        }

        private static byte[] EncodePublicKey(RSAParameters parameters)
        {
            var modulus = parameters.Modulus ?? Array.Empty<byte>();
            var exponent = parameters.Exponent ?? Array.Empty<byte>();
            var result = new byte[4 + modulus.Length + exponent.Length];
            result[0] = (byte)((modulus.Length >> 8) & 0xFF);
            result[1] = (byte)(modulus.Length & 0xFF);
            Buffer.BlockCopy(modulus, 0, result, 2, modulus.Length);
            var offset = 2 + modulus.Length;
            result[offset] = (byte)((exponent.Length >> 8) & 0xFF);
            result[offset + 1] = (byte)(exponent.Length & 0xFF);
            Buffer.BlockCopy(exponent, 0, result, offset + 2, exponent.Length);
            return result;
        }

        private static string FingerprintOf(byte[] publicKey)
        {
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(publicKey ?? Array.Empty<byte>()));
            }
        }

        private static string CertificateFingerprint(X509Certificate certificate)
        {
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(certificate.GetRawCertData()));
            }
        }

        private static string ToHex(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
            {
                builder.Append(b.ToString("x2"));
            }
            return builder.ToString();
        }

        private static void WriteHello(Stream stream, bool useTls)
        {
            var hello = new byte[HelloLength];
            Buffer.BlockCopy(HelloMagic, 0, hello, 0, 4);
            hello[4] = HelloVersion;
            hello[5] = (byte)(useTls ? 1 : 0);
            stream.Write(hello, 0, hello.Length);
            stream.Flush();
        }

        private static void ReadHello(Stream stream, out bool useTls)
        {
            var hello = new byte[HelloLength];
            if (!ReadExact(stream, hello, hello.Length))
            {
                throw new AuthenticationException("未收到安全传输握手头");
            }
            for (var i = 0; i < HelloMagic.Length; i++)
            {
                if (hello[i] != HelloMagic[i])
                {
                    throw new AuthenticationException("安全传输握手头不匹配");
                }
            }
            if (hello[4] != HelloVersion)
            {
                throw new AuthenticationException("安全传输版本不支持");
            }
            useTls = hello[5] == 1;
        }

        private static bool IsAuthenticationFailure(Exception ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                var message = current.Message ?? string.Empty;
                if (message.IndexOf("预共享密钥", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("身份校验", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("证书指纹", StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static byte[] ComputeProof(string psk, byte[] firstNonce, byte[] secondNonce,
            byte[] firstPublic, byte[] secondPublic, string certFingerprint)
        {
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(psk ?? string.Empty)))
            {
                var parts = new[]
                {
                    firstNonce, secondNonce, firstPublic, secondPublic,
                    Encoding.UTF8.GetBytes(certFingerprint ?? string.Empty)
                };
                foreach (var part in parts)
                {
                    if (part != null && part.Length > 0)
                    {
                        hmac.TransformBlock(part, 0, part.Length, null, 0);
                    }
                }
                hmac.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return hmac.Hash;
            }
        }

        private static byte[] DeriveKeyMaterial(string psk, byte[] serverNonce, byte[] clientNonce,
            byte[] serverPublic, byte[] clientPublic, string certFingerprint)
        {
            using (var sha = SHA512.Create())
            {
                using (var memory = new MemoryStream())
                {
                    var pskBytes = Encoding.UTF8.GetBytes(psk ?? string.Empty);
                    memory.Write(pskBytes, 0, pskBytes.Length);
                    memory.Write(serverNonce, 0, serverNonce.Length);
                    memory.Write(clientNonce, 0, clientNonce.Length);
                    memory.Write(serverPublic, 0, serverPublic.Length);
                    memory.Write(clientPublic, 0, clientPublic.Length);
                    var certBytes = Encoding.UTF8.GetBytes(certFingerprint ?? string.Empty);
                    memory.Write(certBytes, 0, certBytes.Length);
                    return sha.ComputeHash(memory.ToArray());
                }
            }
        }

        private static string BuildVerificationCode(byte[] keyMaterial)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(keyMaterial);
                var value = ((uint)hash[0] << 24) | ((uint)hash[1] << 16) | ((uint)hash[2] << 8) | hash[3];
                return (value % 1000000).ToString("D6");
            }
        }

        private static void ResetTimeout(TcpClient tcp)
        {
            try
            {
                tcp.ReceiveTimeout = 0;
                tcp.SendTimeout = 0;
            }
            catch
            {
            }
        }

        private static byte[] RandomBytes(int length)
        {
            var bytes = new byte[length];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            return bytes;
        }

        private static void WriteBytes(Stream stream, byte[] data)
        {
            stream.Write(data, 0, data.Length);
        }

        private static void WriteSizedBytes(Stream stream, byte[] data)
        {
            data = data ?? Array.Empty<byte>();
            var length = new byte[2];
            length[0] = (byte)((data.Length >> 8) & 0xFF);
            length[1] = (byte)(data.Length & 0xFF);
            stream.Write(length, 0, 2);
            stream.Write(data, 0, data.Length);
        }

        private static void WriteSizedString(Stream stream, string text)
        {
            WriteSizedBytes(stream, Encoding.UTF8.GetBytes(text ?? string.Empty));
        }

        private static byte[] ReadSizedBytes(Stream stream)
        {
            var length = new byte[2];
            if (!ReadExact(stream, length, 2))
            {
                throw new AuthenticationException("配对数据不完整");
            }
            var size = (length[0] << 8) | length[1];
            if (size <= 0)
            {
                return Array.Empty<byte>();
            }
            var data = new byte[size];
            if (!ReadExact(stream, data, size))
            {
                throw new AuthenticationException("配对数据不完整");
            }
            return data;
        }

        private static string ReadSizedString(Stream stream)
        {
            return Encoding.UTF8.GetString(ReadSizedBytes(stream));
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int count)
        {
            var offset = 0;
            while (offset < count)
            {
                var read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    return false;
                }
                offset += read;
            }
            return true;
        }

        #endregion
    }
}
