using System.Globalization;

namespace Markio.Text;

/// <summary>
/// 看起来是一个字的几个码位算一个字，规则是 UAX #29。
/// </summary>
/// <remarks>不用 <see cref="StringInfo"/>：它不认印度系文字的连写，和别的端切得不一样，同一篇会比出不同的改动。</remarks>
internal static class Graphemes
{
    private enum Kind { Other, Control, Extend, Joiner, Spacing, Prepend, L, V, T, LV, LVT, Flag, Picture }

    /// <summary>印度系文字走到哪一步了：还没有辅音，有了辅音，辅音后面又有了连写符。</summary>
    private enum Conjunct { None, Consonant, Linked }

    private static readonly CodeSet Pictures = new(UnicodeData.Pictures);
    private static readonly CodeSet Consonants = new(UnicodeData.Consonants);

    /// <summary>类别是占位的附标，却自己算一个字的。</summary>
    private static readonly CodeSet Standing = new("102b-102c 1038 1062-1064 1067-106d 1083 1087-108c 108f 109a-109c 1a61 1a63-1a64 aa7b aa7d 11720-11721");

    /// <summary>类别是占位的附标，规则里却当不占位的，会影响后面接不接得上。</summary>
    private static readonly CodeSet Clinging = new("""
        9be 9d7 b3e b57 bbe bd7 cc0 cc2 cc7-cc8 cca-ccb cd5-cd6 d3e d57 dcf ddf 1715 1734 1b35 1b3b 1b3d 1b43-1b44 1baa 1bf2-1bf3 302e-302f
        a953 a9c0 111c0 11235 1133e 1134d 11357 113b8 113c2 113c5 113c7-113c9 113cf 114b0 114bd 115af 116b6 11930 1193d 11f41 16ff0-16ff1
        1d165-1d166 1d16d-1d172
        """);

    private static readonly CodeSet Prepended = new("600-605 6dd 70f 890-891 8e2 d4e 110bd 110cd 111c2-111c3 113d1 1193f 11941 11a84-11a89 11d46 11f02");

    /// <summary>从 <paramref name="at"/> 开始的一个字到哪里为止。</summary>
    public static int Next(ReadOnlySpan<char> text, int at)
    {
        var code = Code(text, at);
        var end = at + Letter.Width(code);
        // 绝大多数字后面跟的都是另一个字，不用往下细看。
        if (end >= text.Length || IsSimple(code) && IsSimple(text[end])) return end;
        if (code == '\r') return text[end] == '\n' ? end + 1 : end;
        var kind = KindOf(code);
        var isHalfFlag = kind == Kind.Flag;
        // 前面是一个表情，后面只跟过附标。
        var hasPicture = kind == Kind.Picture;
        var conjunct = Consonants.Contains(code) ? Conjunct.Consonant : Conjunct.None;
        while (end < text.Length)
        {
            code = Code(text, end);
            var next = KindOf(code);
            var isConsonant = Consonants.Contains(code);
            var joins = (kind, next) switch
            {
                (Kind.Control, _) or (_, Kind.Control) => false,
                (_, Kind.Extend or Kind.Joiner or Kind.Spacing) or (Kind.Prepend, _) => true,
                (Kind.L, Kind.L or Kind.V or Kind.LV or Kind.LVT) => true,
                (Kind.LV or Kind.V, Kind.V or Kind.T) => true,
                (Kind.LVT or Kind.T, Kind.T) => true,
                (Kind.Joiner, Kind.Picture) => hasPicture,
                (Kind.Flag, Kind.Flag) => isHalfFlag,
                _ => conjunct == Conjunct.Linked && isConsonant,
            };
            if (!joins) break;
            isHalfFlag = next == Kind.Flag && !isHalfFlag;
            hasPicture = next == Kind.Picture || hasPicture && kind != Kind.Joiner && next is (Kind.Extend or Kind.Joiner);
            if (isConsonant) conjunct = Conjunct.Consonant;
            else if (conjunct != Conjunct.None && IsLinker(code)) conjunct = Conjunct.Linked;
            else if (next is not (Kind.Extend or Kind.Joiner) || code == 0x200C) conjunct = Conjunct.None;
            kind = next;
            end += Letter.Width(code);
        }
        return end;
    }

    /// <summary>切成一个个字，最多要 <paramref name="most"/> 个。</summary>
    public static List<string> Split(string text, int most = int.MaxValue)
    {
        var letters = new List<string>(Math.Min(text.Length, most));
        for (var at = 0; at < text.Length && letters.Count < most;)
        {
            var end = Next(text, at);
            letters.Add(text[at..end]);
            at = end;
        }
        return letters;
    }

    /// <summary>
    /// <paramref name="at"/> 是不是两个字的分界，前后至少有一边是 ASCII。后面跟着附标的 <c>/</c> 是另一个字，不当分隔。
    /// </summary>
    public static bool IsEdge(ReadOnlySpan<char> text, int at)
    {
        if (at <= 0 || at >= text.Length) return true;
        var (before, after) = (text[at - 1], text[at]);
        if (before == '\r' && after == '\n') return false;
        if (before < 128 && after < 128) return true;
        if (before is < ' ' or '\x7f' || after is < ' ' or '\x7f') return true;
        return !IsJoined(Code(text, at)) && !Prepended.Contains(CodeBefore(text, at));
    }

    /// <summary>不占位的附标，查找时它会让前面的字变成别的字。</summary>
    public static bool IsExtend(int code) => code >= 0x300 && KindOf(code) == Kind.Extend;

    /// <summary>总是接在前一个字后面的。</summary>
    public static bool IsJoined(int code) => code >= 0x300 && KindOf(code) is Kind.Extend or Kind.Joiner or Kind.Spacing;

    /// <summary>总是和后一个字连在一起的。</summary>
    public static bool IsPrepended(int code) => code >= 0x600 && Prepended.Contains(code);

    public static int Code(ReadOnlySpan<char> text, int at)
    {
        var first = text[at];
        if (!char.IsSurrogate(first)) return first;
        return at + 1 < text.Length && char.IsSurrogatePair(first, text[at + 1]) ? char.ConvertToUtf32(first, text[at + 1]) : Letter.Broken;
    }

    public static int CodeBefore(ReadOnlySpan<char> text, int at)
    {
        var last = text[at - 1];
        if (!char.IsSurrogate(last)) return last;
        return at > 1 && char.IsSurrogatePair(text[at - 2], last) ? char.ConvertToUtf32(text[at - 2], last) : Letter.Broken;
    }

    /// <summary>不会和前后并成一个字的。回车除外，它后面可能是换行。</summary>
    private static bool IsSimple(int code) => code is not '\r' and < 0x300 and not 0xA9 and not 0xAE
        or >= 0x3400 and <= 0x9FFF or >= 0x3000 and <= 0x3029 or >= 0x3031 and <= 0x303C or >= 0x3041 and <= 0x3098 or >= 0xFF00 and <= 0xFF9D;

    private static bool IsLinker(int code) => code is 0x094D or 0x09CD or 0x0ACD or 0x0B4D or 0x0C4D or 0x0D4D;

    private static Kind KindOf(int code)
    {
        switch (code)
        {
            case < 0x20 or >= 0x7F and <= 0x9F: return Kind.Control;
            case < 0x300: return code is 0xA9 or 0xAE ? Kind.Picture : code == 0xAD ? Kind.Control : Kind.Other;
            case 0x200D: return Kind.Joiner;
            case 0x200C or 0xFF9E or 0xFF9F or >= 0x1F3FB and <= 0x1F3FF or >= 0xE0020 and <= 0xE007F: return Kind.Extend;
            case >= 0x1100 and <= 0x115F or >= 0xA960 and <= 0xA97C: return Kind.L;
            case >= 0x1160 and <= 0x11A7 or >= 0xD7B0 and <= 0xD7C6: return Kind.V;
            case >= 0x11A8 and <= 0x11FF or >= 0xD7CB and <= 0xD7FB: return Kind.T;
            case >= 0xAC00 and <= 0xD7A3: return (code - 0xAC00) % 28 == 0 ? Kind.LV : Kind.LVT;
            case >= 0x1F1E6 and <= 0x1F1FF: return Kind.Flag;
            case 0x0E33 or 0x0EB3: return Kind.Spacing;
            // 还没用到的位置里，这几段留给看不见的字。
            case 0x2065 or >= 0xFFF0 and <= 0xFFF8 or 0xE0000 or >= 0xE0002 and <= 0xE001F or >= 0xE0080 and <= 0xE00FF or >= 0xE01F0 and <= 0xE0FFF:
                return Kind.Control;
        }
        if (Prepended.Contains(code)) return Kind.Prepend;
        return Letter.Category(code) switch
        {
            UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark => Kind.Extend,
            UnicodeCategory.SpacingCombiningMark => Standing.Contains(code) ? Kind.Other : Clinging.Contains(code) ? Kind.Extend : Kind.Spacing,
            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Format => Kind.Control,
            _ => Pictures.Contains(code) ? Kind.Picture : Kind.Other,
        };
    }
}
