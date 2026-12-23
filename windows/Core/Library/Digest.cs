using System.Security.Cryptography;
using System.Text;

namespace Markio;

/// <summary>SHA-256，认内容和给请求签名用。</summary>
internal static class Digest
{
    /// <summary>内容相同就是同一版，不看时间。</summary>
    public static string Version(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string Hex(string text) => Version(Encoding.UTF8.GetBytes(text));

    public static byte[] Sign(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
}
