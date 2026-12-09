using System;
using System.Security.Cryptography;
using System.Text;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// PSK 配对：服务端下发随机 nonce，客户端回传 HMAC-SHA256(PSK, nonce)。
    /// 传输层再用 SslStream(TLS 1.2) 包一层，替代 ShareDesk 的明文 TCP。
    /// </summary>
    internal static class RemotePairing
    {
        public const int NonceLength = 16;
        public const int ProofLength = 32;

        public static byte[] CreateNonce()
        {
            var nonce = new byte[NonceLength];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(nonce);
            }
            return nonce;
        }

        public static byte[] ComputeProof(string psk, byte[] nonce)
        {
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(psk ?? string.Empty)))
            {
                return hmac.ComputeHash(nonce);
            }
        }

        public static bool FixedTimeEquals(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length)
            {
                return false;
            }
            var diff = 0;
            for (var i = 0; i < left.Length; i++)
            {
                diff |= left[i] ^ right[i];
            }
            return diff == 0;
        }
    }
}
