using System.Buffers;

namespace Markio.Text;

/// <summary>要找什么。</summary>
/// <param name="IsWholeWord">两头挨着字母、数字、下划线的不要。只管西文：汉字写在一起不分词，照普通的字找。</param>
public sealed record Query(string Words, bool IsRegex = false, bool IsCaseSensitive = false, bool IsWholeWord = false);

/// <summary>找到的一处。<c>^</c> 这样的写法找到的没有字，只是一个位置。</summary>
/// <param name="Groups">正则里的 <c>$1</c>、<c>$2</c>……各是哪一段，没对上的是空的。</param>
public readonly record struct Hit(Span Range, Values<Span?> Groups = default);

/// <summary>正则写错了，<see cref="Exception.Message"/> 是给人看的一句话。</summary>
public sealed class QueryException(string message) : Exception(message);

/// <summary>在一篇里找和替换。哪个线程上都能用。</summary>
public sealed class Finder
{
    private readonly Needle? needle;
    private readonly Pattern? pattern;
    private readonly bool isRegex;

    /// <exception cref="QueryException">正则写错了。</exception>
    public Finder(Query query)
    {
        isRegex = query.IsRegex;
        if (query.Words.Length == 0) return;
        if (isRegex) pattern = new Pattern(query);
        else needle = new Needle(query);
    }

    // 找

    /// <summary>从前往后，互不重叠。</summary>
    /// <param name="within">只在这几段里面找。</param>
    /// <param name="most">找到这么多处就停。</param>
    /// <param name="cancel">取消了马上停，报 <see cref="OperationCanceledException"/>。</param>
    public List<Hit> All(string text, IReadOnlyList<Span>? within = null, int most = int.MaxValue, CancellationToken cancel = default)
    {
        if (pattern is null) return All(text.AsSpan(), within, most, cancel);
        var hits = new List<Hit>();
        foreach (var range in within ?? [new Span(0, text.Length)])
        {
            if (hits.Count < most) pattern.Find(text, Clamped(range, text.Length), most, hits, cancel);
        }
        return hits;
    }

    /// <summary>照字面找的，不用先拼成一整串。</summary>
    internal List<Hit> All(ReadOnlySpan<char> text, IReadOnlyList<Span>? within = null, int most = int.MaxValue, CancellationToken cancel = default)
    {
        var hits = new List<Hit>();
        foreach (var range in within ?? [new Span(0, text.Length)])
        {
            if (hits.Count < most) needle?.Find(text, Clamped(range, text.Length), most, hits, cancel);
        }
        return hits;
    }

    private static Span Clamped(Span range, int count) => new(Math.Clamp(range.Start, 0, count), Math.Clamp(range.End, 0, count));

    /// <summary>从选中的地方往后（往前）的下一处是第几个，到头了绕回去，一处也没有是空的。<paramref name="hits"/> 是 <see cref="All(string, IReadOnlyList{Span}?, int, CancellationToken)"/> 给的。</summary>
    public static int? Next(Span select, IReadOnlyList<Hit> hits, bool isBackward = false)
    {
        if (hits.Count == 0) return null;
        // 正停在没有字的一处上，要再往前走，不然原地打转。
        if (isBackward) return FirstPast(hits, hit => hit.Range.End > select.Start || hit.Range == select) is > 0 and var before ? before - 1 : hits.Count - 1;
        return FirstPast(hits, hit => hit.Range.Start >= select.End && hit.Range != select) is var after && after < hits.Count ? after : 0;
    }

    /// <summary>前一半都不合 <paramref name="isPast"/>、后一半都合的，后一半从第几个开始。</summary>
    internal static int FirstPast<T>(IReadOnlyList<T> items, Func<T, bool> isPast)
    {
        var (low, high) = (0, items.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (isPast(items[middle])) high = middle;
            else low = middle + 1;
        }
        return low;
    }

    // 换

    /// <summary>
    /// 这一处换成什么。正则里 <c>$1</c> 是第一组，<c>$0</c> 是整处，<c>$$</c> 是美元符号，<c>\n</c>、<c>\t</c> 是换行和制表符；不是正则就照字面。
    /// </summary>
    public string Replacement(Hit hit, string text, string words) => new Filler(words, isRegex, new Units(text).Newline).Fill(hit, text);

    /// <summary>这几处都换掉。<paramref name="hits"/> 从前往后排。</summary>
    public TextChange Change(IReadOnlyList<Hit> hits, string text, string words)
    {
        var filler = new Filler(words, isRegex, new Units(text).Newline);
        var edits = new TextEdit[hits.Count];
        for (var at = 0; at < hits.Count; at++) edits[^(at + 1)] = new TextEdit(hits[at].Range, filler.Fill(hits[at], text));
        return new TextChange(new Values<TextEdit>(edits));
    }
}

/// <summary>照字面找的几个字。</summary>
internal sealed class Needle
{
    /// <summary>看这么多字就问一次还要不要。</summary>
    private const int Stride = 1 << 20;

    /// <summary>换行都写成 <c>\n</c>，不分大小写的都是小写。</summary>
    private readonly string words;
    private readonly bool isCaseBlind, isWhole;

    /// <summary>头一个、末一个是不是西文的字，不是就不用看外面。</summary>
    private readonly bool isHeadWordy, isTailWordy;

    /// <summary>头一个字的几种写法，一眼跳过去。</summary>
    private readonly SearchValues<char> heads;

    /// <summary>一个一个字都分得清、也没有换行的，可以整串地找。</summary>
    private readonly bool isExact;

    public Needle(Query query)
    {
        (isCaseBlind, isWhole) = (!query.IsCaseSensitive, query.IsWholeWord);
        var even = query.Words.EvenLines();
        words = isCaseBlind ? LetterCase.Lower(even) : even;
        var all = new Units(query.Words);
        (isHeadWordy, isTailWordy) = (Letter.IsWordy(all.Code(0)), Letter.IsWordy(all.CodeBefore(all.Count)));
        var first = isCaseBlind ? LetterCase.Twins(words[0]) : words[..1];
        heads = SearchValues.Create(words[0] == '\n' ? "\n\r" : first);
        isExact = !words.Contains('\n') && (!isCaseBlind || words.All(unit => unit >= 0x3000 && LetterCase.Twins(unit).Length == 1));
    }

    public void Find(ReadOnlySpan<char> text, Span range, int most, List<Hit> hits, CancellationToken cancel)
    {
        for (var at = range.Start; at < range.End && hits.Count < most;)
        {
            cancel.ThrowIfCancellationRequested();
            at = Find(text, at, Math.Min(at + Stride, range.End), range.End, most, hits);
        }
    }

    /// <summary>从 <paramref name="at"/> 到 <paramref name="stop"/> 之间开头的，不能超过 <paramref name="end"/>。给出接着从哪里找。</summary>
    private int Find(ReadOnlySpan<char> text, int at, int stop, int end, int most, List<Hit> hits)
    {
        while (at < stop)
        {
            var next = isExact ? text[at..Math.Min(end, stop + words.Length - 1)].IndexOf(words) : text[at..stop].IndexOfAny(heads);
            if (next < 0) return stop;
            at += next;
            var tail = isExact ? at + words.Length : Match(text, at, end);
            if (tail < 0 || isWhole && !IsApart(text, at, tail))
            {
                at++;
                continue;
            }
            hits.Add(new Hit(new Span(at, tail)));
            if (hits.Count == most) return end;
            at = tail;
        }
        return at;
    }

    /// <summary>从 <paramref name="at"/> 开始对得上的话，到哪里为止，对不上是 -1。</summary>
    private int Match(ReadOnlySpan<char> text, int at, int end)
    {
        foreach (var want in words)
        {
            if (at >= end) return -1;
            var unit = text[at];
            if (want == '\n' && unit == '\r')
            {
                // 一对 \r\n 算一个换行，只露出一半的不算。
                var isPair = at + 1 < text.Length && text[at + 1] == '\n';
                if (isPair && at + 1 == end) return -1;
                at += isPair ? 2 : 1;
            }
            else if ((isCaseBlind ? LetterCase.Lower(unit) : unit) == want) at++;
            else return -1;
        }
        return at;
    }

    private bool IsApart(ReadOnlySpan<char> text, int from, int to) =>
        !(isHeadWordy && from > 0 && Letter.IsWordy(Graphemes.CodeBefore(text, from))) && !(isTailWordy && to < text.Length && Letter.IsWordy(Graphemes.Code(text, to)));
}

internal static class LineEnds
{
    /// <summary>不管是哪种换行，都写成 <c>\n</c>。</summary>
    public static string EvenLines(this string text) =>
        text.Contains('\r') ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : text;
}

/// <summary>替换成什么，先拆好，一处一处地填。</summary>
internal sealed class Filler
{
    /// <param name="Words">照写的字。空的就是第 <paramref name="Group"/> 组。</param>
    private readonly record struct Part(string? Words, int Group);

    private readonly List<Part> parts = [];

    /// <param name="newline">新写的换行照这一篇原来的来。</param>
    public Filler(string words, bool isRegex, string newline)
    {
        var units = words.EvenLines();
        if (!isRegex)
        {
            parts.Add(new Part(units.Replace("\n", newline, StringComparison.Ordinal), 0));
            return;
        }
        var plain = new System.Text.StringBuilder();
        for (var at = 0; at < units.Length; at++)
        {
            var next = at + 1 < units.Length ? units[at + 1] : '\0';
            switch (units[at], next)
            {
                case ('\n', _):
                    plain.Append(newline);
                    continue;
                case ('\\', 'n'): plain.Append(newline); break;
                // 写明了 `\r\n` 的就是这两个。
                case ('\\', 'r') when string.CompareOrdinal(units, at + 2, "\\n", 0, 2) == 0:
                    plain.Append("\r\n");
                    at += 2;
                    break;
                case ('\\', 'r'): plain.Append('\r'); break;
                case ('\\', 't'): plain.Append('\t'); break;
                case ('\\', '\\' or '$') or ('$', '$'): plain.Append(next); break;
                case ('$', >= '0' and <= '9'):
                    parts.Add(new Part(plain.ToString(), 0));
                    parts.Add(new Part(null, next - '0'));
                    plain.Clear();
                    break;
                default:
                    plain.Append(units[at]);
                    continue;
            }
            at++;
        }
        parts.Add(new Part(plain.ToString(), 0));
    }

    public string Fill(Hit hit, string text)
    {
        if (parts.Count == 1) return parts[0].Words!;
        var output = new System.Text.StringBuilder();
        for (var at = 0; at < parts.Count; at++)
        {
            if (parts[at].Words is { } words)
            {
                output.Append(words);
                continue;
            }
            // 两位的组号真有那么多组才算两位，不然后一个是普通的数字。
            var (number, rest) = (parts[at].Group, parts[at + 1].Words!);
            if (rest.Length > 0 && Ascii.IsDigit(rest[0]) && number * 10 + rest[0] - '0' is > 0 and var two && two <= hit.Groups.Count) (number, rest) = (two, rest[1..]);
            if (number > hit.Groups.Count) output.Append('$').Append(number);
            else if ((number == 0 ? hit.Range : hit.Groups[number - 1]) is { } range) output.Append(text, range.Start, range.Length);
            output.Append(rest);
            at++;
        }
        return output.ToString();
    }
}
