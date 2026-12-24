using System.Security.Cryptography;
using System.Text;

namespace Markio;

/// <summary>一个仓库用哪一种散列。编号都写成小写的十六进制，长度由它定，别处不写死。</summary>
internal sealed class GitFormat
{
    public static readonly GitFormat Sha1 = new("sha1", 20, HashAlgorithmName.SHA1), Sha256 = new("sha256", 32, HashAlgorithmName.SHA256);

    private readonly HashAlgorithmName algorithm;

    private GitFormat(string name, int size, HashAlgorithmName algorithm) => (Name, Size, this.algorithm) = (name, size, algorithm);

    public string Name { get; }

    /// <summary>编号有几个字节，写出来是两倍的字。</summary>
    public int Size { get; }

    /// <summary>没有这个分支的时候，旧编号这么写。</summary>
    public string Zero => new('0', Size * 2);

    public static GitFormat? Named(string name) => name switch { "sha1" => Sha1, "sha256" => Sha256, _ => null };

    public byte[] Sum(ReadOnlySpan<byte> data) => CryptographicOperations.HashData(algorithm, data);

    /// <summary>编号就是内容的散列，前面接上是什么、有多长。</summary>
    public string Id(string kind, ReadOnlySpan<byte> data)
    {
        using var hash = IncrementalHash.CreateHash(algorithm);
        hash.AppendData(Encoding.ASCII.GetBytes($"{kind} {data.Length}\0"));
        hash.AppendData(data);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public bool IsId(string text) => text.Length == Size * 2 && text.All(char.IsAsciiHexDigitLower);
}
