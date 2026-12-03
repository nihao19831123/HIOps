using System;
using System.Security.Cryptography;
using System.Text;

namespace HIOps.EndpointSensor.Core
{
    /// <summary>
    /// 密码学证据防伪签名器 (HMAC-SHA256)
    /// 为取证数据包提供不可篡改的司法/技术验签保障
    /// </summary>
    public static class HmacSigner
    {
        public static string ComputeHmacSha256(string payload, string key)
        {
            if (string.IsNullOrEmpty(payload)) return string.Empty;
            string secret = string.IsNullOrEmpty(key) ? "hiops_evidence_secret_key_2026" : key;
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
            {
                byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                {
                    sb.Append(b.ToString("x2"));
                }
                return sb.ToString();
            }
        }
    }
}
