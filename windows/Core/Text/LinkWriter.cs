using System.Text;
using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>目标写在哪里，决定哪些字符不能直接写。</summary>
internal enum LinkPlace
{
    Wiki,
    /// <summary><c>&lt;…&gt;</c> 里，空格可以直接写。</summary>
    Angle,
    Bare,
    Html,
    /// <summary>网址本身，后面没有东西把它和正文隔开。</summary>
    Auto,
}

/// <summary>把一个目标写成链接里的样子，照着原来的写法。</summary>
internal static class LinkWriter
{
    /// <summary>
    /// 改几个链接的目标。<paramref name="links"/> 是 <paramref name="text"/> 里的全部链接，<paramref name="wanted"/> 是要改的位置和没有
    /// 编码的新目标。写不成就是空的。
    /// </summary>
    /// <remarks>
    /// 写完要重新解析一遍核对：名字里的 <c>$</c>、反引号可能和前面的配成一对，把整个链接变成公式或代码。遇到这种情况，把有风险的字都
    /// 编码再试。
    /// </remarks>
    public static List<TextEdit>? Edits(string text, Values<Link> links, Dictionary<Span, string> wanted)
    {
        foreach (var isCareful in (bool[])[false, true])
        {
            var edits = new Dictionary<Span, TextEdit>();
            // 几个引用式链接共用一处定义，只改一次。
            foreach (var link in links)
            {
                var range = link.TargetRange;
                if (edits.ContainsKey(range) || !wanted.TryGetValue(range, out var target)) continue;
                var place = PlaceOf(link, text);
                // 换成网址时，原来的 `#标题` 是另一篇里的，跟着一起换掉。
                var end = IsExternal(target, place) ? AnchorEnd(text, range.End, place) : range.End;
                edits[range] = new TextEdit(range with { End = end }, Write(target, place, text[range.Start..range.End], isCareful));
            }
            var sorted = edits.Values.OrderByDescending(it => it.Range.Start).ToList();
            if (!ReadsBack(Text.Edits.Put(sorted, text), links, wanted)) continue;
            return sorted.FindAll(it => !text.AsSpan(it.Range.Start, it.Range.Length).SequenceEqual(it.Text));
        }
        return null;
    }

    /// <summary>要改的都改对了，其余的链接一个没变。</summary>
    private static bool ReadsBack(string text, Values<Link> links, Dictionary<Span, string> wanted)
    {
        var after = Analysis.Analyze(text).Links;
        if (after.Count != links.Count) return false;
        for (var at = 0; at < links.Count; at++)
        {
            var (old, now) = (links[at], after[at]);
            var (target, anchor) = (old.Target, old.Anchor);
            if (wanted.TryGetValue(old.TargetRange, out var want))
            {
                var hash = now.IsExternal ? Words.Find(want, '#') : -1;
                if (now.IsExternal) anchor = hash < 0 ? null : want[(hash + 1)..];
                target = hash < 0 ? want : want[..hash];
            }
            // 双链和裸网址读出来是编码过的，查找时会解开。
            var isSame = now.Kind == old.Kind && Fold.Same(now.Anchor, anchor) && (Fold.Same(now.Target, target) || Fold.Same(Target.Decode(now.Target), target));
            if (!isSame) return false;
        }
        return true;
    }

    private static LinkPlace PlaceOf(Link link, string text)
    {
        if (link.Kind is LinkKind.Wiki or LinkKind.Embed) return LinkPlace.Wiki;
        if (link.Kind == LinkKind.Auto) return LinkPlace.Auto;
        if (text[link.Range.Start] == '<') return LinkPlace.Html;
        return link.TargetRange.Start > 0 && text[link.TargetRange.Start - 1] == '<' ? LinkPlace.Angle : LinkPlace.Bare;
    }

    private static bool IsExternal(string target, LinkPlace place) =>
        place == LinkPlace.Wiki ? Target.Named(target, null).IsExternal : Target.HasScheme(target);

    /// <summary>目标后面跟着的 <c>#标题</c> 到哪里为止，没有就是 <paramref name="from"/>。</summary>
    private static int AnchorEnd(string text, int from, LinkPlace place)
    {
        if (from >= text.Length || text[from] is not ('#' or '?' or '\\' or '&')) return from;
        while (from < text.Length && !Ends(from)) from++;
        return from;

        bool Ends(int at) => place switch
        {
            LinkPlace.Wiki => text[at] == '|' || text.AsSpan(at).StartsWith("]]"),
            LinkPlace.Angle => text[at] == '>',
            _ => IsSpace(text[at]) || text[at] is ')' or '>' or '"' or '\'',
        };
    }

    /// <summary>
    /// <paramref name="target"/> 是没有编码过的路径或完整网址，<paramref name="old"/> 是原来写的目标。
    /// </summary>
    /// <remarks>
    /// 该编码的才编码：原来写的是 <c>%E8%8C%B6</c> 就继续这样写，原来写的是“茶”就还写“茶”。<paramref name="isCareful"/> 时除了字母、
    /// 数字和路径里常见的几个符号，全部编码。
    /// </remarks>
    public static string Write(string target, LinkPlace place, string old, bool isCareful)
    {
        var isExternal = IsExternal(target, place);
        if (place == LinkPlace.Wiki) return WriteWiki(target, isExternal, isCareful);
        var escapesAll = place == LinkPlace.Auto || HasEncodedLetters(old);
        var keepsSpaces = place == LinkPlace.Angle && !Words.Has(old, "%20");
        var keepsBrackets = MatchesBrackets(target);
        var output = new StringBuilder();
        foreach (var (at, letter) in Letters(target))
        {
            if (letter == '&' && StartsEntity(target, at))
            {
                output.Append("&amp;");
                continue;
            }
            var isPlain = letter switch
            {
                _ when isCareful && !isExternal && IsRisky(letter) => false,
                ' ' => keepsSpaces && at > 0 && at < target.Length - 1,
                '(' or ')' => keepsBrackets,
                '<' or '>' or '"' or '`' or '\\' or '|' or '$' => false,
                '\'' => place != LinkPlace.Html,
                '#' or '?' => isExternal,
                '%' => isExternal || !StartsEscape(target, at),
                _ => letter < 128 ? letter is >= ' ' and < 0x7F : letter >= 0xA0 && !escapesAll,
            };
            Push(letter, isPlain, output);
        }
        return output.ToString();
    }

    /// <summary>双链里不解码，能直接写的都直接写。写不了的编码，解析时原样找不到会再解码一次。</summary>
    private static string WriteWiki(string target, bool isExternal, bool isCareful)
    {
        var (from, to) = (target.Length - target.TrimStart().Length, target.TrimEnd().Length);
        var isClean = Letters(target).All(IsPlain);
        var output = new StringBuilder();
        foreach (var it in Letters(target)) Push(it.Letter, IsPlain(it) && (isClean || !StartsEscape(target, it.At)), output);
        return output.ToString();

        bool IsPlain((int At, int Letter) it)
        {
            if (it.Letter is '|' or '[' or ']' or < ' ' or >= 0x7F and < 0xA0 || it.Letter == '#' && !isExternal) return false;
            if (isCareful && !isExternal && IsRisky(it.Letter)) return false;
            return it.At >= from && it.At < to;
        }
    }

    /// <summary>一个个码位，和它们从哪里开始。</summary>
    private static IEnumerable<(int At, int Letter)> Letters(string text)
    {
        for (var at = 0; at < text.Length;)
        {
            var code = Graphemes.Code(text, at);
            yield return (at, code);
            at += Letter.Width(code);
        }
    }

    private static void Push(int letter, bool isPlain, StringBuilder output)
    {
        var rune = new Rune(letter);
        if (isPlain)
        {
            output.Append(rune.ToString());
            return;
        }
        Span<byte> bytes = stackalloc byte[4];
        foreach (var unit in bytes[..rune.EncodeToUtf8(bytes)]) output.Append('%').Append(unit.ToString("X2", null));
    }

    private static bool IsRisky(int letter) => !Letter.IsAlphabetOrNumber(letter) && letter is not ('/' or '.' or '-');

    /// <summary><c>%E8</c> 这样编码过的非 ASCII 字符。<c>%20</c> 不算，那只是不得不编码。</summary>
    private static bool HasEncodedLetters(string old) =>
        System.Text.Ascii.IsValid(old) && Enumerable.Range(0, old.Length).Any(at => StartsEscape(old, at) && old[at + 1] >= '8');

    private static bool StartsEscape(string text, int at) =>
        text[at] == '%' && at + 2 < text.Length && char.IsAsciiHexDigit(text[at + 1]) && char.IsAsciiHexDigit(text[at + 2]);

    /// <summary>直接写会被读成实体的 <c>&amp;…;</c>。</summary>
    private static bool StartsEntity(string text, int at)
    {
        var end = at + 1;
        while (end < text.Length && (text[end] == '#' || IsAlphanumeric(text[end]))) end++;
        return end > at + 1 && end < text.Length && text[end] == ';';
    }

    /// <summary>括号成对、嵌套不太深时才能直接写在 <c>(…)</c> 里。</summary>
    private static bool MatchesBrackets(string text)
    {
        var depth = 0;
        foreach (var unit in text)
        {
            if (unit == '(') depth++;
            else if (unit == ')') depth--;
            if (depth is < 0 or > 30) return false;
        }
        return depth == 0;
    }
}
