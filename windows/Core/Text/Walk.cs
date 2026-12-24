using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>在文字里走：一个字、一个词、一行、一列。</summary>
internal readonly partial struct Units
{
    // 一行

    /// <summary>这个位置所在的一行从哪里开始。</summary>
    public int LineStart(int at)
    {
        // 停在一对 \r\n 中间的，那个 \r 不算，要往前再找。
        while (at > 0 && !IsLineStart(at)) at = Slice(0, at - 1).LastIndexOfAny('\n', '\r') + 1;
        return at;
    }

    /// <summary><paramref name="end"/> 是这一行的末尾，下一行从哪里开始。最后一行是空的。</summary>
    public int? LineAfter(int end) => end < count ? AfterNewline(end) : null;

    /// <summary>一对 <c>\r\n</c> 中间不算。</summary>
    public bool IsLineStart(int at) => at == 0 || this[at - 1] == '\n' || this[at - 1] == '\r' && this[at] != '\n';

    // 一个字

    /// <summary>看上去是一个字的，再长也不会超过这么多。</summary>
    private const int Longest = 64;

    /// <summary>绝大多数的字都是一个位置一个，不用细看：半角的、希腊和俄文字母、汉字、假名、拼好的韩文、全角的。</summary>
    private static bool IsSimple(char unit) => unit is not '\r' and < '\u0300' or >= '\u0370' and < '\u0483' or >= '\u048A' and < '\u0530'
        or >= '\u3000' and < '\u302A' or >= '\u3030' and < '\u3099' or >= '\u309B' and < '\u3100' or >= '\u4E00' and < '\uA000'
        or >= '\uAC00' and < '\uD7A4' or >= '\uFF01' and < '\uFF61';

    /// <summary>从 <paramref name="at"/> 开始的一个字到哪里为止：带附标的、拼出来的表情、<c>\r\n</c> 都算一个。</summary>
    public int After(int at)
    {
        if (at >= count) return count;
        if (IsSimple(this[at]) && (at + 1 == count || IsSimple(this[at + 1]))) return at + 1;
        return at + Graphemes.Next(Slice(at, Math.Min(at + Longest, count)), 0);
    }

    /// <summary>到 <paramref name="at"/> 为止的一个字从哪里开始。</summary>
    public int Before(int at)
    {
        if (at <= 1) return 0;
        if (IsSimple(this[at - 1]) && IsSimple(this[at - 2])) return at - 1;
        // 退到一个肯定是字的开头的地方，再往回数。
        var from = at - 1;
        while (from > 0 && at - from < Longest && !(IsSimple(this[from]) && IsSimple(this[from - 1]))) from--;
        if (from > 0 && char.IsLowSurrogate(this[from])) from--;
        while (true)
        {
            var next = After(from);
            if (next >= at) return from;
            from = next;
        }
    }

    /// <summary>落在一个字中间的，退到这个字的前面。</summary>
    public int Floor(int at) => at <= 0 || at >= count ? at : Before(at + 1);

    // 一个词

    /// <summary>连着的同一类算一个词。汉字之间不分词：那要词典，几端的词典不一样。</summary>
    public enum Sort { Blank, Newline, Word, Han, Sign }

    public Sort SortAt(int at)
    {
        var code = Code(at);
        if (IsNewline(this[at])) return Sort.Newline;
        return Letter.IsWhite(code) ? Sort.Blank : Letter.IsWordy(code) ? Sort.Word : Letter.IsHanOrKana(code) ? Sort.Han : Sort.Sign;
    }

    private Sort SortBefore(int at) => SortAt(at - Letter.Width(CodeBefore(at)));

    /// <summary>往后到词尾。先过空格；在行尾就只过换行。</summary>
    public int WordAfter(int at)
    {
        if (at >= count) return count;
        if (SortAt(at) == Sort.Newline) return After(at);
        while (at < count && SortAt(at) == Sort.Blank) at++;
        return at < count && SortAt(at) != Sort.Newline ? RunEnd(at) : at;
    }

    /// <summary>往前到词头。先过空格；在行首就只过换行。</summary>
    public int WordBefore(int at)
    {
        if (at <= 0) return 0;
        if (SortBefore(at) == Sort.Newline) return Before(at);
        while (at > 0 && SortBefore(at) == Sort.Blank) at--;
        return at > 0 && SortBefore(at) != Sort.Newline ? RunStart(at) : at;
    }

    private int RunEnd(int at)
    {
        var sort = SortAt(at);
        while (at < count && SortAt(at) == sort) at += Letter.Width(Code(at));
        return at;
    }

    private int RunStart(int at)
    {
        var sort = SortBefore(at);
        while (at > 0 && SortBefore(at) == sort) at -= Letter.Width(CodeBefore(at));
        return at;
    }

    /// <summary>光标挨着的词，两边都是的取后面那个。</summary>
    public Span? WordAt(int at)
    {
        if (at < count && SortAt(at) is Sort.Word or Sort.Han) return new Span(at > 0 && SortBefore(at) == SortAt(at) ? RunStart(at) : at, RunEnd(at));
        return at > 0 && SortBefore(at) is Sort.Word or Sort.Han ? new Span(RunStart(at), at) : null;
    }

    // 一列

    /// <summary>制表符到下一个 4 的倍数。</summary>
    public const int Tab = 4;

    /// <summary>从 <paramref name="start"/>（行首）到 <paramref name="at"/> 占几列：汉字、表情两列，别的一列。</summary>
    public int Column(int at, int start)
    {
        var column = 0;
        for (var place = start; place < at;)
        {
            var next = After(place);
            column += WidthOf(place, next, column);
            place = next;
        }
        return column;
    }

    /// <summary>
    /// 从 <paramref name="start"/> 起第 <paramref name="column"/> 列在哪里。落在一个字中间的，靠哪头近在哪头，一样近算前面。不够长就是 <paramref name="end"/>。
    /// </summary>
    public int PlaceOf(int column, int start, int end)
    {
        var (now, place) = (0, start);
        while (place < end && now < column)
        {
            var next = After(place);
            var width = WidthOf(place, next, now);
            if (now + width > column) return column - now <= now + width - column ? place : next;
            (now, place) = (now + width, next);
        }
        return place;
    }

    /// <summary><paramref name="from"/> 到 <paramref name="to"/> 的一个字占几列，<paramref name="column"/> 是它前面有几列。</summary>
    private int WidthOf(int from, int to, int column)
    {
        var unit = this[from];
        if (unit == '\t') return Tab - column % Tab;
        if (unit < 0x300 && (to == from + 1 || unit == '\r')) return 1;
        // 后面跟着 U+FE0F 的画成表情。
        var isPicture = Slice(from, to).Contains('\uFE0F');
        if (unit < 0x300) return isPicture ? 2 : 1;
        var isHidden = true;
        for (var at = from; at < to;)
        {
            var code = Code(at);
            if (Letter.IsDouble(code)) return 2;
            isHidden = isHidden && Letter.IsHidden(code);
            at += Letter.Width(code);
        }
        return isPicture ? 2 : isHidden ? 0 : 1;
    }
}

/// <summary>位置在这一行的第几列。汉字占两列，制表符到下一个 4 的倍数，选一列的时候照它对齐。</summary>
public static class Columns
{
    /// <param name="line">这一行的文字，从行首起。</param>
    /// <param name="at">这一行的第几个字。</param>
    public static int Of(string line, int at) => new Units(line).Column(Math.Clamp(at, 0, line.Length), 0);

    /// <summary>这一行的第几列落在第几个字上。落在一个字中间的靠近的那头，不够长就是末尾。</summary>
    public static int Place(string line, int column) => new Units(line).PlaceOf(column, 0, line.Length);
}
