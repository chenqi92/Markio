using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Markio.Text;

[JsonConverter(typeof(JsonStringEnumConverter<TextEncoding>))]
public enum TextEncoding
{
    [JsonStringEnumMemberName("utf8")] Utf8,
    [JsonStringEnumMemberName("utf8_bom")] Utf8Bom,
    [JsonStringEnumMemberName("utf16_le")] Utf16Le,
    [JsonStringEnumMemberName("utf16_be")] Utf16Be,
    [JsonStringEnumMemberName("gb18030")] Gb18030,
}

/// <summary>原文用的换行符。文字里保留着原来的，这里只说明新加的行该用哪种。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Newline>))]
public enum Newline
{
    [JsonStringEnumMemberName("lf")] Lf,
    [JsonStringEnumMemberName("cr_lf")] CrLf,
    /// <summary>两种都有，或者有单独的回车。</summary>
    [JsonStringEnumMemberName("mixed")] Mixed,
}

public enum CodecFailure
{
    /// <summary>二进制文件。</summary>
    Binary,
    /// <summary>认不出是什么编码，猜错会写坏，只能只读。</summary>
    UnknownEncoding,
    /// <summary>有的字写不进这种编码，要改存成 UTF-8。</summary>
    Unencodable,
}

public sealed class CodecException(CodecFailure failure) : Exception(failure.ToString())
{
    public CodecFailure Failure => failure;
}

/// <param name="Text">不含 BOM，换行符保持原样。</param>
public sealed record DecodedText(string Text, TextEncoding Encoding, Newline Newline);

/// <summary>字节和文字之间的转换。没改过的内容读成文字再写回去，逐字节相同；做不到的一律不当文字打开。</summary>
public static class TextCodec
{
    /// <summary>碰上解不开、写不进的字就抛出来，不拿问号顶替。</summary>
    private static readonly Encoding Chinese =
        CodePagesEncodingProvider.Instance.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    /// <summary>
    /// .NET 用的还是 2000 年的字表，这十几个字后来有了正式的码位，别的端读出来是新的。第一个是没人用的空格，换掉以后写不回去，就不会认。
    /// </summary>
    private const string Before = "\uE5E5\uE7C7\u1E3F\uE78D\uE78E\uE78F\uE790\uE791\uE792\uE793\uE794\uE795\uE796\uE81E\uE826\uE82B\uE82C\uE832\uE843\uE854\uE864";
    private const string After = "\u3000\u1E3F\uE7C7\uFE10\uFE12\uFE11\uFE13\uFE14\uFE15\uFE16\uFE17\uFE18\uFE19\u9FB4\u9FB5\u9FB6\u9FB7\u9FB8\u9FB9\u9FBA\u9FBB";

    /// <summary>
    /// 开头几个字节就能认出来的常见二进制文件，补上可能不含空字节的。<c>GIF89a</c> 这种全是字母的不放进来：它们的文件头里总有空字节，
    /// 而笔记可能正好以这几个字开头。
    /// </summary>
    private static readonly byte[][] Heads =
    [
        [.. "%PDF-"u8], [.. "PK\u0003\u0004"u8], [0x1F, 0x8B], [0xFF, 0xD8, 0xFF], [0x89, 0x50, 0x4E, 0x47],
        [0x37, 0x7A, 0xBC, 0xAF], [.. "Rar!\u001A\u0007"u8], [.. "BZh91AY&SY"u8], [0xD0, 0xCF, 0x11, 0xE0],
    ];

    /// <summary>新加的行用什么换行。</summary>
    public static string Characters(this Newline newline) => newline == Newline.CrLf ? "\r\n" : "\n";

    /// <summary>带 BOM 的按 BOM 来；没有 BOM 又不是 UTF-8 的，只有确实像中文的 GB18030 才认，其余不猜。</summary>
    public static DecodedText Decode(ReadOnlySpan<byte> data)
    {
        // 这是 UTF-32 的 BOM，不能当成 UTF-16。
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0, 0])) throw new CodecException(CodecFailure.UnknownEncoding);
        foreach (var encoding in (TextEncoding[])[TextEncoding.Utf8Bom, TextEncoding.Utf16Le, TextEncoding.Utf16Be])
        {
            if (!data.StartsWith(Mark(encoding))) continue;
            var rest = data[Mark(encoding).Length..];
            return Decoded(encoding == TextEncoding.Utf8Bom ? Utf8Text(rest) : Utf16Text(rest, encoding == TextEncoding.Utf16Le), encoding);
        }
        if (IsBinary(data)) throw new CodecException(CodecFailure.Binary);
        if (Utf8Text(data) is { } text) return Decoded(text, TextEncoding.Utf8);
        var isLikely = data.StartsWith((ReadOnlySpan<byte>)[0x84, 0x31, 0x95, 0x33]) || Census.IsChinese(data);
        return Decoded(isLikely ? ChineseText(data) : null, TextEncoding.Gb18030);
    }

    /// <summary>
    /// 不猜，就照 <paramref name="encoding"/> 读。读不通的、写回去不是原样的是空的。开头的标记可有可无，别的都要一字不差。
    /// </summary>
    public static DecodedText? Decode(ReadOnlySpan<byte> data, TextEncoding encoding)
    {
        var mark = Mark(encoding == TextEncoding.Utf8 ? TextEncoding.Utf8Bom : encoding);
        var body = data.StartsWith(mark) ? data[mark.Length..] : data;
        var text = encoding switch
        {
            TextEncoding.Gb18030 => ChineseText(body),
            TextEncoding.Utf16Le or TextEncoding.Utf16Be => Utf16Text(body, encoding == TextEncoding.Utf16Le),
            _ => Utf8Text(body),
        };
        return text is null ? null : new DecodedText(text, encoding, NewlineOf(text));
    }

    private static DecodedText Decoded(string? text, TextEncoding encoding) =>
        text is null ? throw new CodecException(CodecFailure.UnknownEncoding) : new DecodedText(text, encoding, NewlineOf(text));

    /// <summary>换行符原样写出，不做转换。落单的半个字存不进文件，写成 U+FFFD。</summary>
    public static byte[] Encode(string text, TextEncoding encoding)
    {
        switch (encoding)
        {
            case TextEncoding.Utf16Le: return [.. Mark(encoding), .. Encoding.Unicode.GetBytes(text)];
            case TextEncoding.Utf16Be: return [.. Mark(encoding), .. Encoding.BigEndianUnicode.GetBytes(text)];
            case TextEncoding.Gb18030:
                text = Encoding.Unicode.GetString(Encoding.Unicode.GetBytes(text));
                try
                {
                    var bytes = ChineseBytes(text);
                    if (Mapped(Chinese.GetString(bytes), Before, After) == text) return bytes;
                }
                catch (EncoderFallbackException) { }
                catch (DecoderFallbackException) { }
                throw new CodecException(CodecFailure.Unencodable);
            default: return [.. Mark(encoding), .. Encoding.UTF8.GetBytes(text)];
        }
    }

    /// <summary>看起来是不是二进制文件。带 UTF-16 BOM 的文本不算。</summary>
    public static bool IsBinary(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(Mark(TextEncoding.Utf16Le)) || data.StartsWith(Mark(TextEncoding.Utf16Be))) return false;
        foreach (var head in Heads)
        {
            if (data.StartsWith(head)) return true;
        }
        // 和 Git 一样，只在前面找空字节。
        return data[..Math.Min(data.Length, 8000)].Contains((byte)0);
    }

    private static ReadOnlySpan<byte> Mark(TextEncoding encoding) => encoding switch
    {
        TextEncoding.Utf8Bom => [0xEF, 0xBB, 0xBF],
        TextEncoding.Utf16Le => [0xFF, 0xFE],
        TextEncoding.Utf16Be => [0xFE, 0xFF],
        _ => [],
    };

    private static string? Utf8Text(ReadOnlySpan<byte> data) => Utf8.IsValid(data) ? Encoding.UTF8.GetString(data) : null;

    /// <summary>落单的代理项存不进文件，读进来就写不回去了，所以整篇拒绝。</summary>
    private static string? Utf16Text(ReadOnlySpan<byte> data, bool isLittle)
    {
        if (data.Length % 2 != 0) return null;
        var units = new char[data.Length / 2];
        for (var at = 0; at < units.Length; at++)
        {
            var pair = data[(at * 2)..];
            units[at] = (char)(isLittle ? BinaryPrimitives.ReadUInt16LittleEndian(pair) : BinaryPrimitives.ReadUInt16BigEndian(pair));
            if (units[at] == 0) return null;
        }
        for (var at = 0; at < units.Length; at++)
        {
            if (!char.IsSurrogate(units[at])) continue;
            if (at + 1 >= units.Length || !char.IsSurrogatePair(units[at], units[at + 1])) return null;
            at++;
        }
        return new string(units);
    }

    /// <summary>有几个字节组合解得开、写回去却是另一种写法，所以必须真的写一遍来比。</summary>
    private static string? ChineseText(ReadOnlySpan<byte> data)
    {
        try
        {
            var text = Mapped(Chinese.GetString(data), Before, After);
            return data.SequenceEqual(ChineseBytes(text)) ? text : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static byte[] ChineseBytes(string text) => Chinese.GetBytes(Mapped(text, After[1..], Before[1..]));

    private static string Mapped(string text, string from, string to)
    {
        if (text.AsSpan().IndexOfAny(from) < 0) return text;
        var units = text.ToCharArray();
        foreach (ref var unit in units.AsSpan())
        {
            if (from.IndexOf(unit) is >= 0 and var at) unit = to[at];
        }
        return new string(units);
    }

    /// <summary>一处换行都没有时按 LF 算。</summary>
    private static Newline NewlineOf(string text)
    {
        var pairs = text.AsSpan().Count("\r\n");
        var (feeds, returns) = (text.AsSpan().Count('\n') - pairs, text.AsSpan().Count('\r') - pairs);
        if (pairs == 0 && returns == 0) return Newline.Lf;
        return feeds > 0 || returns > 0 ? Newline.Mixed : Newline.CrLf;
    }

    /// <summary>
    /// 解得开不等于就是 GB18030：西欧、韩文、日文、繁体旧编码的字节多半也解得开，只是变成一堆生僻字。这里按 GB2312 的分区数一数，像
    /// 中文才认。
    /// </summary>
    private static class Census
    {
        public static bool IsChinese(ReadOnlySpan<byte> data)
        {
            var (total, symbols, common, rare, late) = (0, 0, 0, 0, 0);
            for (var at = 0; at < data.Length;)
            {
                var lead = data[at];
                if (lead < 0x80)
                {
                    // 有控制字符的不是文字。
                    if (lead < 0x20 && lead is not (9 or 10 or 12 or 13)) return false;
                    at++;
                    continue;
                }
                if (at + 1 >= data.Length) return false;
                var trail = data[at + 1];
                if (trail is >= 0x30 and <= 0x39)
                {
                    at += 4;
                    continue;
                }
                total++;
                at += 2;
                if (trail < 0xA1) continue;
                switch (lead)
                {
                    case >= 0xA1 and <= 0xA3: symbols++; break;
                    // 一级汉字：最常用的 3755 个，按拼音排。拼音从 S 往后的单独数，韩文音节的编码全在这之前。
                    case >= 0xB0 and <= 0xD7:
                        common++;
                        if (lead >= 0xC9) late++;
                        break;
                    case >= 0xD8 and <= 0xF7: rare++; break;
                }
            }
            var words = common + rare;
            return words > 0 && (words + symbols) * 10 >= total * 9 && common * 10 >= words * 7 && (words < 20 || late * 10 >= words);
        }
    }
}
