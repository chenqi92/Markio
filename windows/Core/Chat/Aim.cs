using Markio.Text;

namespace Markio.Chat;

/// <summary>放回笔记的哪里：原来那一段现在在哪，放在后面是哪一行后面。</summary>
public static class Aim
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

    /// <summary>续写的能不能直接接在光标那里。代码、公式、图表里头的接着写；表格、文件头这些，还有自己另起一块的，要放到后面去。</summary>
    public static bool Joins(string text, int at, string words, bool isPlain = false)
    {
        if (isPlain) return true;
        if (Around(text, at) is var (kind, _)) return kind is BlockKind.Code or BlockKind.Math or BlockKind.Diagram && !IsFence(text, at);
        return at > LineStart(text, at) && !StartsBlock(words.TrimStart());
    }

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
        return !select.IsEmpty && (words.Contains('\n') || end < select.End || at > LineEnd(text, end)) ? Apart(text, at, words) : new TextEdit(Span.At(select.End), words);
    }

    /// <summary>中间插进东西就坏掉的几种。</summary>
    private static bool IsSolid(BlockKind kind) => kind is BlockKind.Table or BlockKind.Code or BlockKind.Math or BlockKind.Diagram or BlockKind.Html or BlockKind.Credential;

    public static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    public static int LineEnd(string text, int at) => at >= text.Length ? text.Length : text.IndexOf('\n', at) is >= 0 and var end ? end > at && text[end - 1] == '\r' ? end - 1 : end : text.Length;
}
