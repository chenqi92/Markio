using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Markio;

/// <summary>OneDrive 给文件算的散列，微软自己定的一种。</summary>
/// <remarks>隔着 160 个字节对调两处，算出来还是一样，所以只拿来核对取没取全，和认图片这类附件；一篇字换过几行，不能靠它说没变。</remarks>
internal static class QuickXor
{
    private const int Bits = 160, Step = 11, Size = Bits / 8;

    public static string Of(ReadOnlySpan<byte> data)
    {
        // 第 n 个字节落在第 n × 11 位上，每 160 个转回来一圈，所以先把同一位上的叠到一起。
        Span<byte> stacked = stackalloc byte[Bits];
        stacked.Clear();
        var rest = data;
        for (var words = MemoryMarshal.Cast<byte, ulong>(stacked); rest.Length >= Bits; rest = rest[Bits..])
        {
            var next = MemoryMarshal.Cast<byte, ulong>(rest[..Bits]);
            for (var at = 0; at < words.Length; at++) words[at] ^= next[at];
        }
        for (var at = 0; at < rest.Length; at++) stacked[at] ^= rest[at];
        Span<byte> hash = stackalloc byte[Size];
        hash.Clear();
        for (var at = 0; at < Bits; at++)
        {
            var (place, shift) = Math.DivRem(at * Step % Bits, 8);
            hash[place] ^= (byte)(stacked[at] << shift);
            hash[(place + 1) % Size] ^= (byte)(stacked[at] >> (8 - shift));
        }
        Span<byte> length = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(length, data.Length);
        for (var at = 0; at < length.Length; at++) hash[Size - length.Length + at] ^= length[at];
        return Convert.ToBase64String(hash);
    }

    /// <summary>像是这一种，不是别的。</summary>
    public static bool IsOne(string? hash) => hash is { Length: 28 } && Convert.TryFromBase64String(hash, stackalloc byte[Size + 1], out var size) && size == Size;
}

/// <summary>Dropbox 给文件算的散列：每 4 MiB 算一次 SHA-256，拼起来再算一次。</summary>
internal static class ContentHash
{
    private const int Block = 4 << 20;

    public static string Of(ReadOnlySpan<byte> data)
    {
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> one = stackalloc byte[SHA256.HashSizeInBytes];
        for (var rest = data; !rest.IsEmpty; rest = rest[Math.Min(Block, rest.Length)..])
        {
            SHA256.HashData(rest[..Math.Min(Block, rest.Length)], one);
            all.AppendData(one);
        }
        return Convert.ToHexStringLower(all.GetHashAndReset());
    }

    public static bool IsOne(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);
}
