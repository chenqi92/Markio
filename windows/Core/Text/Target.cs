using System.Text;
using System.Text.Unicode;
using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>链接的目标，拆成路径和标题两段。</summary>
/// <param name="Path">站内的已经解码；站外的保持原样，解码会改变网址的意思。</param>
/// <param name="Url">站外的完整地址。</param>
internal sealed record Target(string Path, string? Anchor, bool IsExternal, string Url)
{
    /// <summary><paramref name="url"/> 是去掉 Markdown 转义以后的完整地址。</summary>
    public static Target Of(string url)
    {
        var isExternal = HasScheme(url);
        var hash = IsMail(url) ? -1 : url.IndexOf('#');
        var place = hash < 0 ? url : url[..hash];
        var rest = hash < 0 ? "" : url[(hash + 1)..];
        if (isExternal) return new Target(place, rest.Length == 0 ? null : rest, true, url);
        var query = place.IndexOf('?');
        var path = Decode(query < 0 ? place : place[..query]);
        // `a%3Ab.md` 解码以后像是有协议名，补上 `./` 才不会被当成站外地址。
        if (HasScheme(path)) path = "./" + path;
        return new Target(path, rest.Length == 0 ? null : Decode(rest), false, url);
    }

    /// <summary>双链里写的目标，不解码。</summary>
    public static Target Named(string name, string? anchor) =>
        new(name, anchor, Scheme(name) is { } scheme && Words.Starts(name[scheme.Length..], "://"), name);

    /// <summary>解开 <c>%E8%8C%B6</c> 这样的写法。解出来不是 UTF-8 就保持原样。</summary>
    public static string Decode(string text)
    {
        if (!text.Contains('%')) return text;
        var source = Encoding.UTF8.GetBytes(text);
        var (bytes, count) = (new byte[source.Length], 0);
        for (var at = 0; at < source.Length; count++)
        {
            if (source[at] == '%' && at + 2 < source.Length && Hex(source[at + 1]) is { } high && Hex(source[at + 2]) is { } low)
            {
                bytes[count] = (byte)(high << 4 | low);
                at += 3;
            }
            else bytes[count] = source[at++];
        }
        var found = bytes.AsSpan(0, count);
        return Utf8.IsValid(found) ? Encoding.UTF8.GetString(found) : text;
    }

    private static int? Hex(byte unit) => unit switch
    {
        >= (byte)'0' and <= (byte)'9' => unit - '0',
        >= (byte)'A' and <= (byte)'F' => unit - 'A' + 10,
        >= (byte)'a' and <= (byte)'f' => unit - 'a' + 10,
        _ => null,
    };

    /// <summary>有协议名，或者以 <c>//</c> 开头：这样的地址不归链接规则管。</summary>
    public static bool HasScheme(string url) => Words.Starts(url, "//") || Scheme(url) is not null;

    /// <summary>协议名。只有一个字母的不算，那多半是 Windows 的盘符。</summary>
    public static string? Scheme(string url)
    {
        var colon = url.IndexOf(':');
        if (colon < 2 || !IsLetter(url[0])) return null;
        for (var at = 1; at < colon; at++)
        {
            if (!IsAlphanumeric(url[at]) && url[at] is not ('+' or '-' or '.')) return null;
        }
        return url[..colon];
    }

    /// <summary>邮箱里的 <c>#</c> 是名字的一部分，不是标题。</summary>
    private static bool IsMail(string url) => string.Equals(Scheme(url), "mailto", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 原文 <paramref name="from"/> 到 <paramref name="to"/> 里能替换的那一段：站内链接到 <c>?</c> 或 <c>#</c> 为止，
    /// 站外链接只去掉 <c>#</c> 以后的。
    /// </summary>
    public static Span Place(Units text, int from, int to, string url)
    {
        if (IsMail(url)) return new Span(from, to);
        var (isExternal, at) = (HasScheme(url), from);
        while (at < to)
        {
            var (unit, width) = (text[at], 1);
            // `\#` 和 `&#35;` 解码后就是 `#`，也是路径的结尾。
            if (unit == '\\' && at + 1 < to && IsPunctuation(text[at + 1])) (unit, width) = (text[at + 1], 2);
            else if (unit == '&' && Entity.Scan(text, at, to) is { } entity) (unit, width) = (entity.Text[0], entity.Length);
            if (unit == '#' || unit == '?' && !isExternal) break;
            at += width;
        }
        return new Span(from, at);
    }
}
