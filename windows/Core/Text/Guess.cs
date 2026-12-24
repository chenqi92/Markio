namespace Markio.Text;

/// <summary>快速打开时，打的几个字和一个名字像不像。</summary>
/// <remarks>
/// 用空格分开的几个词都要对得上，先后不论。名字里有的比路径里有的好，开头的比中间的好，连着的比隔开的好。
/// </remarks>
/// <param name="Score">越大越像。</param>
/// <param name="Marks">名字里对上的是哪几段。</param>
public sealed record Guess(int Score, Values<Span> Marks)
{
    /// <summary>对不上就是空的。<paramref name="words"/> 空着什么都对得上。</summary>
    public static Guess? Of(string words, string name, string path = "")
    {
        var (score, marks) = (0, new List<Span>());
        var (own, whole) = (Folded(name), Folded(path));
        foreach (var word in Folded(words).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Find(word, own, name) is { } found)
            {
                score += found.Score;
                marks.AddRange(found.Marks);
            }
            else if (Find(word, whole, whole) is { } far) score += far.Score / 5;
            else return null;
        }
        // 一样像的，名字短的在前。
        return new Guess(score * 100 - Math.Min(name.Length, 99), [.. Joined(marks)]);
    }

    private static (int Score, List<Span> Marks)? Find(string word, string text, string raw)
    {
        if (Whole(word, text, raw) is not (>= 0 and var at)) return Apart(word, text, raw);
        var score = at == 0 ? word.Length == text.Length ? 1200 : 1000 : IsHead(at, raw) ? 800 : 600;
        return (score, [new Span(at, at + word.Length)]);
    }

    /// <summary>整个连着出现在哪里，词头上的优先。</summary>
    private static int Whole(string word, string text, string raw)
    {
        var first = text.IndexOf(word, StringComparison.Ordinal);
        for (var at = first; at >= 0; at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
        {
            if (at == 0 || IsHead(at, raw)) return at;
        }
        return first;
    }

    /// <summary>几个字隔着出现，先后不变。隔得越开越不像，落在词头上的好一些。</summary>
    private static (int, List<Span>)? Apart(string word, string text, string raw)
    {
        var (score, marks, last) = (300, new List<Span>(), -1);
        foreach (var unit in word)
        {
            var next = text.IndexOf(unit, last + 1);
            if (next < 0) return null;
            if (last >= 0) score -= Math.Min(next - last - 1, 20) * 4;
            if (next == 0 || IsHead(next, raw)) score += 20;
            marks.Add(new Span(next, next + 1));
            last = next;
        }
        return (Math.Clamp(score, 1, 500), marks);
    }

    /// <summary>一个词从这里开始：前面是标点空格，或者大小写、中西文在这里换了。</summary>
    private static bool IsHead(int at, string raw)
    {
        var (before, now) = (KindOf(raw[at - 1]), KindOf(raw[at]));
        return before != now && (before, now) != (Kind.Upper, Kind.Lower);
    }

    private enum Kind { Lower, Upper, Digit, Wide, Mark }

    private static Kind KindOf(char unit) => unit switch
    {
        >= 'a' and <= 'z' => Kind.Lower,
        >= 'A' and <= 'Z' => Kind.Upper,
        >= '0' and <= '9' => Kind.Digit,
        <= '\x7f' => Kind.Mark,
        _ => Kind.Wide,
    };

    /// <summary>只管英文大小写和全角的字母数字，每个字还占原来那么多。</summary>
    private static string Folded(string text) =>
        string.Create(text.Length, text, (output, text) =>
        {
            for (var at = 0; at < output.Length; at++) output[at] = Ascii.Lower(text[at] is >= '\uFF01' and <= '\uFF5E' ? (char)(text[at] - 0xFEE0) : text[at]);
        });

    private static List<Span> Joined(List<Span> marks)
    {
        var all = new List<Span>();
        foreach (var mark in marks.OrderBy(it => it.Start).ThenBy(it => it.End))
        {
            if (all.Count > 0 && mark.Start <= all[^1].End) all[^1] = all[^1] with { End = Math.Max(all[^1].End, mark.End) };
            else all.Add(mark);
        }
        return all;
    }
}
