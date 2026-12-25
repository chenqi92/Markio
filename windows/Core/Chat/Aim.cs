using System.Text.RegularExpressions;
using Markio.Text;

namespace Markio.Chat;

/// <summary>放回笔记的哪里：原来那一段现在在哪，放在后面是哪一行后面。</summary>
public static partial class Aim
{
    /// <summary>
    /// 原来 <paramref name="was"/> 里的那一段，现在在 <paramref name="now"/> 的哪里。说不清是空的，那就只能拷贝。
    /// 先比前后没动过的；两头都动过的，两边全文都只有这一处才算，不拿最近的一处去猜。
    /// </summary>
    public static Span? Place(string was, Span range, string now)
    {
        if (range.IsEmpty) return null;
        var head = was.AsSpan().CommonPrefixLength(now);
        if (range.End <= head) return range;
        var tail = SameTail(was.AsSpan(head), now.AsSpan(head));
        if (range.Start >= was.Length - tail) return range.Shifted(now.Length - was.Length);
        var words = was[range.Start..range.End];
        return Only(was, words) is null || Only(now, words) is not { } at ? null : new Span(at, at + words.Length);
    }

    /// <summary>
    /// 原来光标在 <paramref name="at"/>，现在在哪里。续写只要这一个点：前面、后面改过几个字都说得清，两头都改过的才去认光标跟前那几句。
    /// </summary>
    public static int? Point(string was, int at, string now)
    {
        var head = was.AsSpan().CommonPrefixLength(now);
        if (at <= head) return at;
        if (at >= was.Length - SameTail(was.AsSpan(head), now.AsSpan(head))) return at + now.Length - was.Length;
        return Place(was, new Span(Math.Max(0, at - 160), at), now)?.End;
    }

    private static int SameTail(ReadOnlySpan<char> one, ReadOnlySpan<char> two)
    {
        var (count, most) = (0, Math.Min(one.Length, two.Length));
        // 几十兆的一篇，一大段一大段地比。
        for (var step = 1 << 16; step > 0; step >>= 4)
        {
            while (count + step <= most && one.Slice(one.Length - count - step, step).SequenceEqual(two.Slice(two.Length - count - step, step))) count += step;
        }
        return count;
    }

    private static int? Only(string text, string words) =>
        text.IndexOf(words, StringComparison.Ordinal) is >= 0 and var at && text.IndexOf(words, at + 1, StringComparison.Ordinal) < 0 ? at : null;

    /// <summary>选到哪里为止。选到了下一行开头的，末尾是上一行。</summary>
    private static int Tail(string text, Span range)
    {
        var end = Math.Min(range.End, text.Length);
        while (end > range.Start && text[end - 1] is '\n' or '\r') end--;
        return end;
    }

    /// <summary>放在后面，插在哪里：那一行的末尾。表格、代码、公式、账号块、文件头里的，挪到那一整块后面。</summary>
    /// <param name="isPlain">一串字，没有这些块。</param>
    public static int After(string text, Span range, bool isPlain = false)
    {
        var end = Tail(text, range);
        return !isPlain && Around(text, end) is var (_, block) ? LineEnd(text, block.End) : LineEnd(text, end);
    }

    /// <summary>这里是哪一整块，到它最后一行的末尾为止。中间插得进东西的不算。文件头没有种类。</summary>
    private static (BlockKind? Kind, Span Range)? Around(string text, int at)
    {
        var about = Analysis.Analyze(text);
        if (about.Front?.Range is { } front && Trimmed(front) is var head && head.Start <= at && at <= head.End) return (null, head);
        foreach (var it in about.Blocks) if (IsSolid(it.Kind) && Trimmed(it.Range) is var own && own.Start <= at && at <= own.End) return (it.Kind, own);
        return null;

        Span Trimmed(Span range) => new(range.Start, range.Start + text.AsSpan(range.Start, range.Length).TrimEnd("\r\n").Length);
    }

    /// <summary>
    /// 从光标接着写。代码、公式、图表里头的原样接上；表格、文件头这些中间插不进东西的，放到那一整块后面；自己另起一块的另起一段；别的接在光标那里。
    /// </summary>
    public static TextEdit Onward(string text, int at, string words, bool isPlain = false)
    {
        words = words.TrimStart('\n');
        var here = new TextEdit(Span.At(at), words);
        if (isPlain) return here;
        if (Around(text, at) is var (kind, block)) return kind is BlockKind.Code or BlockKind.Math or BlockKind.Diagram && !IsFence(text, at) ? here : Apart(text, LineEnd(text, block.End), words);
        if (Bare(text, at, words) is { } own) return here with { Text = own };
        var lead = text[LineStart(text, at)..at];
        // 列表后面接着列一条的，挨着放在下一行，缩进跟着这一行。
        if (Marks(lead).Exists(IsItem) && IsListed(words)) return Below(text, LineEnd(text, at), Under(Even(words), Indent(lead), isFirst: true, isFresh: true));
        return lead.Length == 0 || StartsBlock(words.TrimStart()) ? Apart(text, After(text, Span.At(at)), words) : here with { Text = Spaced(text, at, words) };
    }

    // 记号和缩进

    /// <summary>行首连着的几个记号：引用、标题、列表、方框。</summary>
    private static List<string> Marks(string line) => [.. Sign().Match(line).Groups[1].Captures.Select(one => one.Value)];

    private static bool IsItem(string mark) => mark[0] is not ('>' or '#' or '[');

    /// <summary>头一行就是列着的一条。</summary>
    private static bool IsListed(string words) => Marks(words) is [var first, ..] && IsItem(first);

    /// <summary>行首的空白和引用记号，下面几行都要跟着它。</summary>
    private static string Indent(string line) => Edge().Match(line).Value;

    /// <summary>
    /// 光标那一行只有空白和记号的，接上去写什么：重复的记号去掉，下面几行跟着缩进。那一行写着字的、放不进这一行的是空的。
    /// </summary>
    private static string? Bare(string text, int at, string words)
    {
        var lead = text[LineStart(text, at)..at];
        if (lead.Length == 0 || Sign().Match(lead).Length < lead.Length || !text.AsSpan(at, LineEnd(text, at) - at).IsWhiteSpace()) return null;
        var (own, rest, isFresh) = (Marks(lead), Even(words), IsListed(words));
        if (own.Count == 0) return isFresh ? Under(rest, lead, isFirst: false, isFresh) : null;
        rest = rest.TrimStart(' ', '\t');
        foreach (var mark in own) if (Marks(rest) is [var first, ..] && (mark[0] == first[0] || IsItem(mark) && IsItem(first))) rest = rest[first.Length..];
        // 一条里面再起一张表、一段代码，挤在一行就坏了。
        return rest.Length == 0 || own[^1][0] != '>' && StartsBlock(rest) ? null : Under(rest, Indent(lead), isFirst: false, isFresh);
    }

    /// <summary>几行一起往左挪，靠得最前的一行顶到头。</summary>
    private static string Even(string words)
    {
        var lines = words.Split('\n');
        var least = lines.Where(line => line.Trim().Length > 0).Select(line => line.Length - line.TrimStart(' ').Length).DefaultIfEmpty().Min();
        return least == 0 ? words : string.Join('\n', lines.Select(line => line.Length > least ? line[least..] : ""));
    }

    /// <summary>几行跟着 <paramref name="edge"/>。光是缩进的，列着一条一条的才跟。</summary>
    /// <param name="isFirst">头一行也要添。</param>
    /// <param name="isFresh">从最前面写起的，整个往右挪；不然是照光标那里的缩进写的，已经够了就不动。</param>
    private static string Under(string words, string edge, bool isFirst, bool isFresh)
    {
        var (lines, isQuote) = (words.Split('\n'), edge.Contains('>'));
        var items = lines.Skip(1).Where(IsListed).ToList();
        var isKept = !isQuote && (items.Count == 0 || !isFresh && items.TrueForAll(line => line.StartsWith(edge, StringComparison.Ordinal)));
        for (var at = isFirst ? 0 : 1; at < lines.Length; at++)
        {
            if (at > 0 && isKept || isQuote && lines[at].TrimStart().StartsWith('>')) continue;
            lines[at] = lines[at].Trim().Length > 0 ? edge + lines[at] : isQuote ? edge.TrimEnd() : "";
        }
        return string.Join('\n', lines);
    }

    /// <summary>挨着放在 <paramref name="at"/> 那一行下面。再下面是别的一段的，空一行。</summary>
    private static TextEdit Below(string text, int at, string words)
    {
        var next = text.IndexOf('\n', at) is >= 0 and var end ? text[(end + 1)..LineEnd(text, end + 1)] : "";
        return new TextEdit(Span.At(at), "\n" + words.TrimEnd('\n') + (next.Trim().Length == 0 || IsListed(next) || Indent(next).Length > 0 ? "" : "\n"));
    }

    /// <summary>西文后面接西文，中间空一格。汉字不空。</summary>
    private static string Spaced(string text, int at, string words)
    {
        if (words.Length == 0) return words;
        var isStart = at > 0 && words.AsSpan().TrimStart("([\"“‘*_`") is [var first, ..] && IsWest(first) && !char.IsWhiteSpace(words[0]) && (IsWest(text[at - 1]) || Stops.Contains(text[at - 1]) && !IsNumber(first));
        var isEnd = at < text.Length && IsWest(text[at]) && (IsWest(words[^1]) || Stops.Contains(words[^1]));
        return (isStart ? " " : "") + words + (isEnd ? " " : "");

        // 3.14、12:30 是一个数。
        bool IsNumber(char next) => at > 1 && char.IsAsciiDigit(next) && char.IsAsciiDigit(text[at - 2]) && text[at - 1] is '.' or ',' or ':';
    }

    private const string Stops = ".!?,;:)]%";

    private static bool IsWest(char one) => one < 0x2E80 && char.IsLetterOrDigit(one);

    [GeneratedRegex(@"^[ \t]*(?:(>[ ]?|\#{1,6}[ \t]+|(?:[-*+]|[0-9]{1,9}[.)])[ \t]+|\[[ xX]\][ \t]+)[ \t]*)*", RegexOptions.CultureInvariant)]
    private static partial Regex Sign();

    [GeneratedRegex(@"^[ \t]*(?:>[ ]?[ \t]*)*", RegexOptions.CultureInvariant)]
    private static partial Regex Edge();

    /// <summary>围栏那一行。接在它后面，围栏就坏了。</summary>
    private static bool IsFence(string text, int at) => text.AsSpan(LineStart(text, at)..LineEnd(text, at)).TrimStart(" \t>") is ['`', '`', '`', ..] or ['~', '~', '~', ..] or ['$', '$', ..];

    private static bool StartsBlock(string words) => words is ['#' or '>' or '|' or '`' or '$', ..] or ['-' or '*' or '+', ' ', ..] || words.TakeWhile(char.IsAsciiDigit).Count() is > 0 and var count && words.AsSpan(count).StartsWith(". ");

    /// <summary>另起一段放在 <paramref name="at"/> 那一行后面，上下都隔开。</summary>
    public static TextEdit Apart(string text, int at, string words)
    {
        var isBlank = LineStart(text, at) is var start && text.AsSpan(start, at - start).IsWhiteSpace();
        var next = text.IndexOf('\n', at) is >= 0 and var end ? LineEnd(text, end + 1) : text.Length;
        return new TextEdit(Span.At(at), (isBlank ? "" : "\n\n") + words.Trim('\n') + (text.AsSpan(at, next - at).IsWhiteSpace() ? "" : "\n"));
    }

    /// <summary>放到光标处。选着字的放在它后面；好几行的、选着整行的、选在表格和代码里的另起一段，不从中间插进去。</summary>
    public static TextEdit Insert(string text, Span select, string words, bool isPlain = false)
    {
        var (end, at) = (Tail(text, select), After(text, select, isPlain));
        if (!select.IsEmpty && (words.Contains('\n') || end < select.End || at > LineEnd(text, end))) return Apart(text, at, words);
        var here = select.End;
        // 代码、表格里头的原样放；别处接得上：重复的记号去掉，西文之间空一格。
        return new TextEdit(Span.At(here), isPlain || Around(text, here) is not null ? words : select.IsEmpty && Bare(text, here, words) is { } own ? own : Spaced(text, here, words));
    }

    /// <summary>中间插进东西就坏掉的几种。</summary>
    private static bool IsSolid(BlockKind kind) => kind is BlockKind.Table or BlockKind.Code or BlockKind.Math or BlockKind.Diagram or BlockKind.Html or BlockKind.Credential;

    public static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    public static int LineEnd(string text, int at) => at >= text.Length ? text.Length : text.IndexOf('\n', at) is >= 0 and var end ? end > at && text[end - 1] == '\r' ? end - 1 : end : text.Length;
}
