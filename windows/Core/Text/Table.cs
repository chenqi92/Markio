using static Markio.Text.Ascii;

namespace Markio.Text;

internal static class Table
{
    /// <summary>一行分成几格，两头的竖线不算。<c>\|</c> 不隔开。</summary>
    public static List<Span> Cells(Units text, int from, int end)
    {
        end = text.Trim(from, end).End;
        var cells = new List<Span>();
        for (var at = from < end && text[from] == '|' ? from + 1 : from; at < end; at++)
        {
            var start = at;
            while (at < end && text[at] != '|') at += text[at] == '\\' ? 2 : 1;
            at = Math.Min(at, end);
            cells.Add(new Span(start, at));
        }
        return cells;
    }

    /// <summary><c>| :-- | --: |</c> 这一行说明各列怎么对齐。不是这样的行返回空的。</summary>
    public static List<CellAlign>? Aligns(Units text, int from, int end)
    {
        if (text.Slice(from, end).ContainsAnyExcept("-|: \t")) return null;
        var aligns = new List<CellAlign>();
        foreach (var cell in Cells(text, from, end))
        {
            var (start, stop) = text.Trim(cell.Start, cell.End);
            if (start >= stop) return null;
            var (left, right) = (text[start] == ':', text[stop - 1] == ':');
            var dashes = stop - start - (left ? 1 : 0) - (right ? 1 : 0);
            if (dashes <= 0 || text.Run('-', start + (left ? 1 : 0)) != dashes) return null;
            aligns.Add(left && right ? CellAlign.Center : right ? CellAlign.End : CellAlign.Start);
        }
        return aligns.Count == 0 ? null : aligns;
    }
}

internal static class Callout
{
    /// <summary><c>&gt; [!tip]- 标题</c>：类型，和标题从哪里开始。</summary>
    public static (string Kind, int Title)? Header(Units text, int quote, int end)
    {
        var open = text[quote + 1] == ' ' ? quote + 2 : quote + 1;
        if (open + 2 >= end || text[open] != '[' || text[open + 1] != '!') return null;
        var close = text.Find(']', open + 2, end);
        if (close <= open + 2) return null;
        var title = close + 1;
        if (title < end && text[title] is '+' or '-') title++;
        if (title < end && !Letter.IsWhite(text[title])) return null;
        var name = text.Text(open + 2, close);
        var bar = Words.Find(name, '|');
        return (Kind(bar < 0 ? name : name[..bar]), Math.Min(title + 1, end));
    }

    /// <summary>GitHub 和 Obsidian 的写法合成同一套名字。认不出的原样留着，界面按普通提示画。</summary>
    private static string Kind(string name) => Words.Key(name, "-") switch
    {
        "hint" => "tip",
        "check" or "done" => "success",
        "help" or "faq" => "question",
        "attention" => "warning",
        "fail" or "missing" => "failure",
        "error" => "danger",
        "cite" => "quote",
        "summary" or "tldr" => "abstract",
        var kind => kind,
    };
}

/// <summary>放服务器地址、账号、密码的代码块。</summary>
internal static class Credential
{
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> Names =
        new HashSet<string>(["server", "conn", "connection", "credential", "credentials", "cred", "secret"], StringComparer.OrdinalIgnoreCase)
            .GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>开头的字母数字是不是账号块的名字。<c>server{1}</c>、<c>server:prod</c> 也算，宁可多藏。</summary>
    public static bool IsNamed(Units text, int from, int end)
    {
        from = text.SkipBlanks(from, end);
        var at = from;
        while (at < end && (IsAlphanumeric(text[at]) || text[at] is '-' or '_')) at++;
        return at - from is >= 4 and <= 11 && Names.Contains(text.Slice(from, at));
    }

    /// <summary>一行是不是账号块的开头。前面的缩进、引用和列表符号都不看，怎么嵌套都认得出。</summary>
    public static Stray? Opener(Units text, int from, int end)
    {
        if (FenceIn(text, from, end) is not { } fence) return null;
        var info = fence.At + fence.Length;
        // 反引号后面还有反引号的是一行之内的代码，不是围栏。
        if (fence.Mark == '`' && text.Find('`', info, end) >= 0) return null;
        return IsNamed(text, info, end) ? fence : null;
    }

    /// <summary>一行里打头的围栏。</summary>
    private static Stray? FenceIn(Units text, int from, int end)
    {
        for (var at = from; at < end; at++)
        {
            var unit = text[at];
            if (unit is ' ' or '\t' or '>' or '-' or '*' or '+' or '.' or ')' || IsDigit(unit)) continue;
            if (unit is not ('`' or '~')) return null;
            var length = text.Run(unit, at);
            return length >= 3 ? new Stray(at, unit, length) : null;
        }
        return null;
    }

    /// <summary>
    /// 没写对的账号块：上一个代码块忘了结尾，包在 HTML 里，缩进多了，开头那一行被别的写法吞掉。照普通内容处理会把密码带进搜索和
    /// 发布页，所以从它的开头藏到结尾。
    /// </summary>
    public static Stray[] Strays(List<Stray> openers, Sketch sketch)
    {
        var (found, next) = (new List<Stray>(), 0);
        for (var index = 0; index < sketch.Nodes.Count; index++)
        {
            var node = sketch.Nodes[index];
            if (!node.Kind.IsLeaf()) continue;
            for (; next < openers.Count && openers[next].At < node.End; next++)
            {
                if (!IsWritten(openers[next], index, node, sketch)) found.Add(openers[next]);
            }
        }
        found.AddRange(openers[next..]);
        return [.. found.Select(it => it with { At = it.At - sketch.Start })];
    }

    /// <summary>自己就是写对的账号块；或者用更长的、另一种围栏包起来，而且写完整的，那是在演示写法。</summary>
    private static bool IsWritten(Stray opener, int index, in Node node, Sketch sketch)
    {
        foreach (var fence in sketch.Fences.All)
        {
            if (fence.Node != index) continue;
            return opener.At == node.Start || opener.At > node.Start && fence.IsClosed && (fence.Mark != opener.Mark || fence.Length > opener.Length);
        }
        return false;
    }

    /// <summary>从 <paramref name="opener"/> 藏到哪里：结尾那一行的行尾，没有结尾就到文末。</summary>
    public static int End(Stray opener, Units text)
    {
        var line = new LineCursor(text) { Next = opener.At };
        line.Read();
        while (line.Next < text.Count)
        {
            line.Read();
            if (FenceIn(text, line.Start, line.End) is { } fence && fence.Mark == opener.Mark && fence.Length >= opener.Length
                && line.IsBlankFrom(fence.At + fence.Length)) return line.End;
        }
        return int.MaxValue;
    }
}
