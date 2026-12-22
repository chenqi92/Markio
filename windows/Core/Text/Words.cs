using System.Text;

namespace Markio.Text;

/// <summary>
/// 按“看起来的一个字”来找、来切。记号后面跟着附标就成了别的字，不当记号，几个平台都这样算。
/// </summary>
internal static class Words
{
    /// <summary>去掉两头的空白。零宽字符不算空白，去掉就和原文对不上了。</summary>
    public static string Trimmed(string text) => text.Trim();

    /// <summary>第一个单独的 <paramref name="sign"/>，没有就是 -1。</summary>
    public static int Find(string text, char sign, int from = 0)
    {
        for (var at = text.IndexOf(sign, from); at >= 0; at = text.IndexOf(sign, at + 1))
        {
            if (IsAlone(text, at)) return at;
        }
        return -1;
    }

    /// <summary>最后一个单独的 <paramref name="sign"/>，没有就是 -1。</summary>
    public static int FindLast(string text, char sign)
    {
        for (var at = text.LastIndexOf(sign); at >= 0; at = at == 0 ? -1 : text.LastIndexOf(sign, at - 1))
        {
            if (IsAlone(text, at)) return at;
        }
        return -1;
    }

    private static bool IsAlone(string text, int at) => Graphemes.IsEdge(text, at) && Graphemes.IsEdge(text, at + 1);

    public static bool Starts(string text, string head) => text.StartsWith(head, StringComparison.Ordinal) && Graphemes.IsEdge(text, head.Length);

    /// <summary>开头是不是 <paramref name="signs"/> 里单独的一个。</summary>
    public static bool StartsWithAny(string text, string signs) => text.Length > 0 && signs.Contains(text[0]) && Graphemes.IsEdge(text, 1);

    public static bool Ends(string text, string tail) => text.EndsWith(tail, StringComparison.Ordinal) && Graphemes.IsEdge(text, text.Length - tail.Length);

    /// <summary>按 <paramref name="sign"/> 切开，空的不要。</summary>
    public static List<string> Split(string text, char sign) => [.. SplitAll(text, sign).Where(part => part.Length > 0)];

    /// <summary>按 <paramref name="sign"/> 切开，空的也留着。</summary>
    public static List<string> SplitAll(string text, char sign)
    {
        var (parts, start) = (new List<string>(), 0);
        for (var at = Find(text, sign); at >= 0; at = Find(text, sign, start))
        {
            parts.Add(text[start..at]);
            start = at + 1;
        }
        parts.Add(text[start..]);
        return parts;
    }

    /// <summary>按空白切开，连着的空白算一处。</summary>
    public static List<string> SplitWhite(string text)
    {
        var (parts, start, at) = (new List<string>(), 0, 0);
        while (at < text.Length)
        {
            // 前面有要连着写的，空白就是那个字的一部分。
            if (!Letter.IsWhite(text[at]) || at > 0 && !IsControl(text[at]) && Graphemes.IsPrepended(Graphemes.CodeBefore(text, at)))
            {
                at++;
                continue;
            }
            if (start < at) parts.Add(text[start..at]);
            at = AfterWhite(text, at);
            start = at;
        }
        if (start < at) parts.Add(text[start..]);
        return parts;
    }

    public static bool IsWhite(string text) => SplitWhite(text).Count == 0;

    /// <summary>去掉结尾的空白，连同写在空白上的附标。</summary>
    public static string TrimEnd(string text)
    {
        var end = text.Length;
        while (end > 0)
        {
            var at = end;
            while (at > 0 && Graphemes.IsJoined(Graphemes.CodeBefore(text, at))) at -= Letter.Width(Graphemes.CodeBefore(text, at));
            if (at == 0 || !Letter.IsWhite(text[at - 1]) || AfterWhite(text, at - 1) < end) break;
            if (at > 1 && !IsControl(text[at - 1]) && Graphemes.IsPrepended(Graphemes.CodeBefore(text, at - 1))) break;
            end = at - 1;
        }
        return text[..end];
    }

    /// <summary>空白和写在它上面的附标算一个字。换行这些上面写不了附标。</summary>
    private static int AfterWhite(string text, int at)
    {
        if (IsControl(text[at++])) return at;
        while (at < text.Length && Graphemes.IsJoined(Graphemes.Code(text, at))) at += Letter.Width(Graphemes.Code(text, at));
        return at;
    }

    private static bool IsControl(char white) => white is < ' ' or '\x85' or '\u2028' or '\u2029';

    /// <summary>有没有 <paramref name="part"/>。后面紧跟着附标的不算。</summary>
    public static bool Has(string text, string part) => FindPart(text, part, 0) >= 0;

    /// <summary>全部换掉。后面紧跟着附标的不动。</summary>
    public static string Replace(string text, string old, string with)
    {
        var at = FindPart(text, old, 0);
        if (at < 0) return text;
        var (output, start) = (new StringBuilder(text.Length), 0);
        for (; at >= 0; at = FindPart(text, old, start))
        {
            output.Append(text, start, at - start).Append(with);
            start = at + old.Length;
        }
        return output.Append(text, start, text.Length - start).ToString();
    }

    private static int FindPart(string text, string part, int from)
    {
        for (var at = text.IndexOf(part, from, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
        {
            var end = at + part.Length;
            if (end == text.Length || !Graphemes.IsExtend(Graphemes.Code(text, end))) return at;
        }
        return -1;
    }

    /// <summary>比较名字用的写法：不分大小写，连着的空白算一个空格。</summary>
    public static string Key(string text, string gap = " ")
    {
        var isPlain = true;
        for (var at = 0; at < text.Length && isPlain; at++) isPlain = text[at] is > ' ' and < '\x7f' or >= '\u3041' and <= '\u3096' or >= '\u4E00' and <= '\u9FFF';
        return Fold.Lower(isPlain ? text : string.Join(gap, SplitWhite(text)));
    }
}
