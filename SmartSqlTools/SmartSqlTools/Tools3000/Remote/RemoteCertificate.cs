using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 运行时生成自签名证书，供 SslStream 服务端使用；身份校验仍由 PSK 完成。
    /// </summary>
    internal static class RemoteCertificate
    {
        private static readonly object SyncRoot = new object();
        private static X509Certificate2 _certificate;

        public static X509Certificate2 Get()
        {
            if (_certificate != null)
            {
                return _certificate;
            }
            lock (SyncRoot)
            {
                if (_certificate != null)
                {
                    return _certificate;
                }
                using (var rsa = RSA.Create(2048))
                {
                    var request = new CertificateRequest(
                        "CN=SmartSqlTools Remote",
                        rsa,
                        HashAlgorithmName.SHA256,
                        RSASignaturePadding.Pkcs1);
                    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                    request.CertificateExtensions.Add(new X509KeyUsageExtension(
                        X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                        false));
                    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                        new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") },
                        false));

                    var certificate = request.CreateSelfSigned(
                        DateTimeOffset.UtcNow.AddDays(-1),
                        DateTimeOffset.UtcNow.AddYears(5));
                    // SChannel 无法使用 CertificateRequest 生成的临时 CNG 密钥，
                    // 必须落到持久化密钥容器后再交给 SslStream，否则握手会报
                    // “安全通道没有可用的凭证”(SEC_E_NO_CREDENTIALS)。
                    // 用当前用户容器而不是机器容器：普通用户无管理员权限时也能完成 TLS，
                    // 不会每次都降级到 PSK-AES。
                    var pfx = certificate.Export(X509ContentType.Pfx);
                    _certificate = new X509Certificate2(
                        pfx,
                        (string)null,
                        X509KeyStorageFlags.UserKeySet |
                        X509KeyStorageFlags.PersistKeySet |
                        X509KeyStorageFlags.Exportable);
                }
                return _certificate;
            }
        }
    }
}
