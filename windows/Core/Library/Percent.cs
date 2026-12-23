using System.Globalization;
using System.Text;

namespace Markio;

/// <summary>名字写进网址、从网址里读出来。</summary>
internal static class Percent
{
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    /// <summary>路径写进网址，斜杠留着，别的拿不准的一律编码。</summary>
    public static string Encode(string path)
    {
        var output = new StringBuilder(path.Length * 3);
        foreach (var unit in Encoding.UTF8.GetBytes(path))
        {
            if (char.IsAsciiLetterOrDigit((char)unit) || unit is (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~' or (byte)'/') output.Append((char)unit);
            else output.Append('%').Append(unit.ToString("X2", CultureInfo.InvariantCulture));
        }
        return output.ToString();
    }

    /// <summary>连斜杠也编码。</summary>
    public static string EncodeAll(string text) => Encode(text).Replace("/", "%2F");

    /// <summary>解不通的（单独的百分号、不是 UTF-8）就是空的，多半是对面根本没编码。</summary>
    public static string? Decode(string text)
    {
        if (!text.Contains('%')) return text;
        var bytes = new List<byte>(text.Length);
        for (var at = 0; at < text.Length; at++)
        {
            if (text[at] != '%')
            {
                // 没编码的字也可能混在里面。
                var width = char.IsHighSurrogate(text[at]) && at + 1 < text.Length ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(text.Substring(at, width)));
                at += width - 1;
                continue;
            }
            if (at + 2 >= text.Length || !byte.TryParse(text.AsSpan(at + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var unit)) return null;
            bytes.Add(unit);
            at += 2;
        }
        try
        {
            return Strict.GetString([.. bytes]);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// 已经编好码的网址，一个字都不许系统再改：签过名的，改了对面就不认；名字也可能变成另一个。看不懂就是空的。
    /// </summary>
    public static Uri? Exact(string text) =>
        Uri.TryCreate(text, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }, out var url) && url.Scheme is "http" or "https" ? url : null;
}
