using Markio.Text;

namespace Markio.Writing;

/// <summary>量源码里的字有多宽。同一个字只问一次。</summary>
public interface ICodeRuler
{
    /// <summary>一个西文字多宽，制表符照它的四倍对齐。</summary>
    double Cell { get; }

    /// <param name="letter">看起来是一个字的，可能由几个码位拼成。</param>
    double Width(string letter);
}

/// <summary>屏幕上的一行：第几行文字折出来的第几截。</summary>
/// <param name="Range">这一截在原文哪里，不含换行符。</param>
/// <param name="IsLast">这一行文字到这里为止。</param>
public readonly record struct CodeRow(int Line, int Part, Span Range, bool IsLast);

/// <summary>一行里连着画的一截。制表符把一行切开，每一截自己有个起点。</summary>
public readonly record struct CodePiece(Span Range, double X);

/// <summary>
/// 源码那一面怎么排：哪一行折成几截、收着哪几行、每个字在多远。只记每一行折几截，字还在 <see cref="Draft"/> 里，几十 MB 也不另抄一份。只在界面线程上用。
/// </summary>
public sealed class CodeLayout
{
    /// <summary>一行太长的，每隔这么多字记一次有多远，不用每次从行首量起。</summary>
    private const int Mark = 1024;

    /// <summary>缩进几列一层，制表符也照它对齐。</summary>
    public const int Tab = Units.Tab;

    private readonly Draft draft;
    private readonly ICodeRuler ruler;

    /// <summary>每个字多宽。没量过的是负一，要和后面的字拼在一起看的是负二。</summary>
    private readonly float[] widths = new float[char.MaxValue + 1];
    private readonly Dictionary<string, double> joined = [];
    private readonly Dictionary<int, Fold> known = [];
    private IReadOnlyList<Span> hidden = [];

    /// <summary>每一行折成几截，和它上面一共露着几行。</summary>
    private int[] counts = [];
    private int[] tops = [0];
    private int lines;

    /// <summary>从第几行起，<see cref="tops"/> 是旧的。</summary>
    private int stale;
    private double widest;

    /// <summary>一行文字折在哪几处，和每隔一段有多远。</summary>
    private sealed record Fold(int[] Starts, double[] Marks);

    private const float Unknown = -1, Joined = -2;

    public CodeLayout(Draft draft, ICodeRuler ruler)
    {
        (this.draft, this.ruler) = (draft, ruler);
        Array.Fill(widths, Unknown);
        for (var one = ' '; one < 0x7F; one++) widths[one] = (float)ruler.Cell;
        // 看不见的控制符也占一格，画成一个点，不然不知道那里有东西。
        for (var one = '\0'; one < ' '; one++) widths[one] = (float)ruler.Cell;
        widths[0x7F] = widths[0x85] = widths[0x2028] = widths[0x2029] = (float)ruler.Cell;
        for (var one = 0xD800; one < 0xE000; one++) widths[one] = Joined;
        Renew();
    }

    private Units Text => draft.Document.Text;

    /// <summary>一行最多多宽，无穷大是不折。</summary>
    public double Room { get; private set; } = double.PositiveInfinity;

    public bool IsWrapped => !double.IsInfinity(Room);

    /// <summary>一共露着几行。</summary>
    public int Count
    {
        get
        {
            Fill();
            return tops[lines];
        }
    }

    /// <summary>不折行的时候，最宽的一行有多宽。只量过最长的和看过的，横着滚用。</summary>
    public double Widest => widest;

    // 数每一行折几截

    /// <summary>整篇重新数。</summary>
    public void Renew()
    {
        lines = draft.Lines.Count;
        (counts, tops, stale) = (new int[lines + lines / 8 + 16], new int[lines + lines / 8 + 17], 0);
        known.Clear();
        for (var line = 0; line < lines; line++) counts[line] = CountOf(line);
        Measure();
    }

    /// <summary>这一栏变宽变窄了，或者改成折行、不折行。</summary>
    public void Use(double room)
    {
        room = Math.Max(room, ruler.Cell * 8);
        if (room == Room) return;
        Room = room;
        Renew();
    }

    /// <summary>收着哪几行，从前往后，互不重叠。</summary>
    public void Hide(IReadOnlyList<Span> now)
    {
        if (now.SequenceEqual(hidden)) return;
        (hidden, stale) = (now, 0);
    }

    /// <summary>字改过了，跟着改。</summary>
    /// <param name="edits">从后往前排。</param>
    /// <param name="top">屏幕最上面是第几行。</param>
    /// <returns>那一行上面多出来几行，屏幕上的字才不会自己跳。</returns>
    public int Edited(IReadOnlyList<TextEdit> edits, int top = 0)
    {
        if (edits.Count == 0) return 0;
        var (index, grown) = (draft.Lines, edits.Sum(it => it.Text.Length - it.Range.Length));
        Fill();
        var from = index.LineAt(edits[^1].Range.Start);
        var to = index.LineAt(Math.Clamp(edits[0].Range.End + grown, 0, index.Length));
        var more = index.Count - lines;
        var old = tops[Math.Min(from, lines)];
        var (isAbove, before) = (from < lines && tops[Math.Clamp(to - more + 1, 0, lines)] <= top, tops[Math.Clamp(to - more + 1, 0, lines)] - old);
        Splice(from, to, more);
        // 折着的那几行跟着挪，等人重新数好之前不会一闪一闪地打开。
        if (hidden.Count > 0 && more != 0) hidden = [.. hidden.Select(span => span.Start > from ? span.Shifted(more) : span.End > from + 1 ? new Span(span.Start, span.End + more) : span).Where(span => span.Length > 0)];
        lines = index.Count;
        known.Clear();
        for (var line = from; line <= to; line++) counts[line] = CountOf(line);
        stale = Math.Min(stale, Math.Max(0, from - 1));
        if (!IsWrapped) for (var line = from; line <= Math.Min(to, from + 200); line++) widest = Math.Max(widest, WidthOf(line));
        if (!isAbove) return 0;
        Fill();
        return tops[Math.Min(to + 1, lines)] - tops[from] - before;
    }

    private void Splice(int from, int to, int more)
    {
        if (more == 0) return;
        if (lines + more + 1 > counts.Length)
        {
            Array.Resize(ref counts, lines + more + (lines + more) / 8 + 16);
            Array.Resize(ref tops, counts.Length + 1);
        }
        var end = to - more + 1;
        Array.Copy(counts, end, counts, to + 1, lines - end);
    }

    private void Fill()
    {
        if (stale >= lines && tops.Length > lines) return;
        var (at, next) = (stale, 0);
        while (next < hidden.Count && hidden[next].End <= at) next++;
        for (var line = at; line < lines; line++)
        {
            while (next < hidden.Count && hidden[next].End <= line) next++;
            var isHidden = next < hidden.Count && line >= hidden[next].Start;
            tops[line + 1] = tops[line] + (isHidden ? 0 : counts[line]);
        }
        stale = lines;
    }

    private void Measure()
    {
        widest = 0;
        if (IsWrapped) return;
        var (index, longest, most) = (draft.Lines, 0, -1);
        for (var line = 0; line < lines; line++)
        {
            var length = index.Range(line).Length;
            if (length > most) (longest, most) = (line, length);
        }
        if (lines > 0) widest = WidthOf(longest);
    }

    /// <summary>这一行到哪里为止，不含换行符。</summary>
    public Span Content(int line)
    {
        var (range, text) = (draft.Lines.Range(line), Text);
        var end = range.End;
        while (end > range.Start && text[end - 1] is '\n' or '\r') end--;
        return new Span(range.Start, end);
    }

    private int CountOf(int line)
    {
        if (!IsWrapped) return 1;
        var own = Content(line);
        // 就算个个都是最宽的制表符也放得下，不用一个一个看。
        return own.Length * ruler.Cell * Units.Tab <= Room ? 1 : Walk(own, null) + 1;
    }

    private Fold FoldOf(int line)
    {
        var own = Content(line);
        if (known.TryGetValue(own.Start, out var fold)) return fold;
        if (known.Count > 400) known.Clear();
        if (!IsWrapped) return known[own.Start] = new Fold([own.Start], Marks(own));
        var starts = new List<int> { own.Start };
        Walk(own, starts);
        return known[own.Start] = new Fold([.. starts], []);
    }

    /// <summary>不能放在一行开头的。</summary>
    private const string NoStart = "，。、；：？！）》」』】〉〕…—’”％·,.;:?!)]}";

    /// <summary>从头走一遍，看要折几次。西文在词和词之间折，汉字哪里都能折，标点不放在行首。</summary>
    /// <remarks>打开大文件时头一趟就要走几十万行，等不到它自己慢慢编译好。</remarks>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private int Walk(Span own, List<int>? starts)
    {
        var text = Text;
        var words = text.Slice(own.Start, own.End);
        if (!words.ContainsAnyExceptInRange(' ', '~')) return WalkEven(own, starts);
        var (count, start, x, most) = (0, 0, 0.0, Room + 0.01);
        for (var at = 0; at < words.Length;)
        {
            var unit = words[at];
            var (next, width) = (at + 1, (double)widths[unit]);
            if (unit == '\t' || width < 0 || next < words.Length && !IsAlone(words[next]))
            {
                (next, width) = Letter(own.Start + at, own.End, x);
                next -= own.Start;
            }
            // 词后面跟着的一个空格可以伸出去，不单独拿到下一行。
            if (x + width <= most || at == start || unit == ' ' && words[at - 1] != ' ')
            {
                (x, at) = (x + width, next);
                continue;
            }
            var cut = at;
            while (cut > start && !CanCut(text, words[cut - 1], own.Start + cut)) cut = text.Before(own.Start + cut) - own.Start;
            // 从折的地方重新量：制表符对齐的位置变了。
            (start, x) = (cut > start ? cut : at, 0);
            at = start;
            count++;
            starts?.Add(own.Start + start);
        }
        return count;
    }

    /// <summary>全是西文的，每个字一样宽，直接跳到该折的地方。日志、代码大多是这样的行。</summary>
    private int WalkEven(Span own, List<int>? starts)
    {
        var (text, count, start, fits) = (Text, 0, own.Start, Math.Max(1, (int)((Room + 0.01) / ruler.Cell)));
        while (start + fits is var at && at < own.End)
        {
            if (text[at] == ' ' && text[at - 1] != ' ' && ++at >= own.End) break;
            var cut = at;
            while (cut > start && !CanCut(text, text[cut - 1], cut)) cut--;
            start = cut > start ? cut : at;
            count++;
            starts?.Add(start);
        }
        return count;
    }

    private static bool CanCut(Units text, char before, int at)
    {
        var after = text[at];
        if (before is ' ' or '\t') return after is not (' ' or '\t');
        if (char.IsAsciiLetterOrDigit(before) && after < 0x2E80) return false;
        if (before is '-' or '/' or ',' or ';' or '|' && after != ' ') return !NoStart.Contains(after);
        return (before >= 0x2E80 || after >= 0x2E80) && !char.IsLowSurrogate(after) && !NoStart.Contains(after) && before is not ('（' or '《' or '「' or '『' or '【' or '“' or '‘' or '〈' or '〔' or '(' or '[' or '{');
    }

    /// <summary>从 <paramref name="at"/> 起的一个字到哪里、占多宽。<paramref name="x"/> 是它前面有多远。</summary>
    private (int Next, double Width) Letter(int at, int end, double x)
    {
        var (text, unit) = (Text, Text[at]);
        if (unit == '\t')
        {
            var stop = ruler.Cell * Units.Tab;
            return (at + 1, (Math.Floor(x / stop + 0.001) + 1) * stop - x);
        }
        var next = at + 1 < end ? text[at + 1] : 'a';
        var width = widths[unit];
        // 后面紧跟着普通的字，它自己就是一个；不然看看是不是和后面的拼在一起。
        if (width >= 0 && IsAlone(next)) return (at + 1, width);
        var stopAt = Math.Min(text.After(at), end);
        if (stopAt == at + 1)
        {
            if (width == Unknown) widths[unit] = (float)(width = (float)ruler.Width(unit.ToString()));
            return (stopAt, width >= 0 ? width : ruler.Cell);
        }
        var letter = text.Text(at, stopAt);
        if (!joined.TryGetValue(letter, out var known)) joined[letter] = known = ruler.Width(letter);
        return (stopAt, known);
    }

    /// <summary>最常见的几种：它不会和前面的字拼在一起。</summary>
    private static bool IsAlone(char next) => next < 0x300 || next is >= '\u3000' and < '\uD800' && next is not (>= '\u302A' and <= '\u302F') and not ('\u3099' or '\u309A') || next is > '\uFF00' and < '\uFF9E';

    private double[] Marks(Span own)
    {
        if (own.Length <= Mark) return [];
        var (marks, x) = (new List<double> { 0 }, 0.0);
        for (var at = own.Start; at < own.End;)
        {
            var (next, width) = Letter(at, own.End, x);
            // 落在一个字中间的，记它前面的那头。
            for (var place = own.Start + marks.Count * Mark; place < next; place += Mark) marks.Add(place > at ? -x - 1 : x);
            x += width;
            at = next;
        }
        marks.Add(x);
        return [.. marks];
    }

    private double WidthOf(int line)
    {
        var own = Content(line);
        return own.Length > Mark ? FoldOf(line).Marks[^1] : Measured(own.Start, own.End, own.End, 0);
    }

    /// <summary>从 <paramref name="from"/> 走到 <paramref name="to"/> 有多远，起点在 <paramref name="x"/>。</summary>
    private double Measured(int from, int to, int end, double x)
    {
        while (from < to)
        {
            var (next, width) = Letter(from, end, x);
            if (next > to) break;
            x += width;
            from = next;
        }
        return x;
    }

    // 第几行、多远

    /// <summary>露着的第 <paramref name="at"/> 行，出界的收回来。</summary>
    public CodeRow Row(int at)
    {
        Fill();
        at = Math.Clamp(at, 0, Math.Max(0, tops[lines] - 1));
        // 收着的几行和它后面的一行起点一样，要的是后面那个。
        var line = Array.BinarySearch(tops, 0, lines + 1, at);
        if (line < 0) line = ~line - 1;
        else while (line + 1 < lines && tops[line + 1] == at) line++;
        return RowOf(Math.Clamp(line, 0, lines - 1), at - tops[Math.Clamp(line, 0, lines - 1)]);
    }

    private CodeRow RowOf(int line, int part)
    {
        var own = Content(line);
        if (!IsWrapped) return new CodeRow(line, 0, own, true);
        var starts = FoldOf(line).Starts;
        part = Math.Clamp(part, 0, starts.Length - 1);
        var isLast = part == starts.Length - 1;
        return new CodeRow(line, part, new Span(starts[part], isLast ? own.End : starts[part + 1]), isLast);
    }

    /// <summary>第几行起头。收着的算在露着的那一行上。</summary>
    public int Top(int line)
    {
        Fill();
        line = Math.Clamp(line, 0, lines);
        return line < lines && IsHidden(line) ? Math.Max(0, tops[line] - 1) : tops[line];
    }

    public bool IsHidden(int line) => hidden.Any(span => span.Contains(line));

    /// <summary>这一处在屏幕上第几行。</summary>
    public int At(int place)
    {
        var line = draft.Lines.LineAt(Math.Clamp(place, 0, draft.Length));
        var top = Top(line);
        if (!IsWrapped || IsHidden(line)) return top;
        var starts = FoldOf(line).Starts;
        var part = starts.AsSpan().BinarySearch(place);
        return top + (part >= 0 ? part : Math.Max(0, ~part - 1));
    }

    /// <summary>这一处离这一行的起点多远。</summary>
    public double X(CodeRow row, int place)
    {
        place = Math.Clamp(place, row.Range.Start, row.Range.End);
        var end = Content(row.Line).End;
        var (from, x) = Near(row, place - row.Range.Start);
        return Measured(from, place, end, x);
    }

    /// <summary>从哪里量起最省事。</summary>
    private (int From, double X) Near(CodeRow row, int offset)
    {
        if (IsWrapped || offset < Mark) return (row.Range.Start, 0);
        var marks = FoldOf(row.Line).Marks;
        var at = Math.Min(offset / Mark, marks.Length - 2);
        while (at > 0 && marks[at] < 0) at--;
        return (row.Range.Start + Math.Max(at, 0) * Mark, at > 0 ? marks[at] : 0);
    }

    /// <summary>点在这一行多远的地方，落在哪两个字中间。</summary>
    public int Place(CodeRow row, double x)
    {
        var (at, now) = (row.Range.Start, 0.0);
        if (!IsWrapped && row.Range.Length > Mark)
        {
            var marks = FoldOf(row.Line).Marks;
            var near = 0;
            for (var one = 1; one < marks.Length - 1; one++) if (marks[one] >= 0 && marks[one] <= x) near = one;
            (at, now) = (row.Range.Start + near * Mark, marks[near]);
        }
        var end = Content(row.Line).End;
        while (at < row.Range.End)
        {
            var (next, width) = Letter(at, end, now);
            if (now + width > x) return now + width / 2 > x ? at : Inside(row, next);
            (at, now) = (next, now + width);
        }
        return Inside(row, row.Range.End);
    }

    /// <summary>折行的地方是下一截的开头，这一截最右边只能到它前面一个字。</summary>
    private int Inside(CodeRow row, int place) => row.IsLast || place < row.Range.End || row.Range.IsEmpty ? place : Math.Max(row.Range.Start, Text.Before(place));

    /// <summary>点在这一行多远的地方是第几列，过了末尾接着往外数。选一列用。</summary>
    public int Column(CodeRow row, double x)
    {
        var start = draft.Lines.Start(row.Line);
        var end = X(row, row.Range.End);
        if (x > end + ruler.Cell / 2) return Text.Column(row.Range.End, start) + (int)Math.Round((x - end) / ruler.Cell);
        return Text.Column(Place(row, x), start);
    }

    /// <summary>这一行里看得见的几截，制表符不画，占着地方。</summary>
    public IReadOnlyList<CodePiece> Pieces(CodeRow row, double left = 0, double right = double.PositiveInfinity)
    {
        var (pieces, text, end) = (new List<CodePiece>(), Text, Content(row.Line).End);
        var from = left <= 0 ? row.Range.Start : Place(row, left);
        // 往前多带两个字，露出半边的也画上。
        for (var more = 0; more < 2 && from > row.Range.Start; more++) from = Math.Max(row.Range.Start, text.Before(from));
        var (at, x) = (from, X(row, from));
        var (start, startX) = (at, x);
        while (at < row.Range.End && x < right)
        {
            var (next, width) = Letter(at, end, x);
            if (text[at] == '\t')
            {
                if (at > start) pieces.Add(new CodePiece(new Span(start, at), startX));
                (start, startX) = (next, x + width);
            }
            (at, x) = (next, x + width);
        }
        if (at > start) pieces.Add(new CodePiece(new Span(start, at), startX));
        if (!IsWrapped) widest = Math.Max(widest, x);
        return pieces;
    }

    /// <summary>这一行里看得见的制表符各从多远开始。要画出来的时候用。</summary>
    public IReadOnlyList<double> Stops(CodeRow row, double left = 0, double right = double.PositiveInfinity)
    {
        var (stops, text, end) = (new List<double>(), Text, Content(row.Line).End);
        var at = left <= 0 ? row.Range.Start : Place(row, left);
        for (var x = X(row, at); at < row.Range.End && x < right;)
        {
            var (next, width) = Letter(at, end, x);
            if (text[at] == '\t') stops.Add(x);
            (at, x) = (next, x + width);
        }
        return stops;
    }

    /// <summary>这一行开头空着几列，全是空的行是负一。画缩进线用。</summary>
    public int Indent(int line)
    {
        var own = Content(line);
        var at = Text.SkipBlanks(own.Start, own.End);
        return at == own.End ? -1 : Text.Column(at, own.Start);
    }

    // 上下走

    /// <summary>上下走的时候，每个光标本来想停在多远的地方。</summary>
    private readonly Dictionary<int, double> wanted = [];

    /// <summary>光标上下走几行，照屏幕上看到的走，跳过收着的。走过短的一行，再到长的还回原来那么远。</summary>
    public Carets Step(Carets carets, int rows, bool isSelecting)
    {
        var (goals, moved, count) = (new Dictionary<int, double>(), new List<Carets.Caret>(), Count);
        foreach (var caret in carets.All)
        {
            var at = At(caret.Head);
            var x = wanted.TryGetValue(caret.Head, out var last) ? last : X(Row(at), caret.Head);
            var goal = at + rows;
            // 到头了再走，就停在最前面、最后面。
            var head = goal < 0 && at == 0 ? 0 : goal >= count && at == count - 1 ? Content(Row(at).Line).End : Place(Row(Math.Clamp(goal, 0, count - 1)), x);
            goals[head] = x;
            moved.Add(new Carets.Caret(isSelecting ? caret.Anchor : head, head));
        }
        wanted.Clear();
        foreach (var (head, x) in goals) wanted[head] = x;
        return new Carets(moved, carets.Main);
    }

    /// <summary>左右走过、点过、打过字，刚才想停的地方不算了。</summary>
    public void Forget() => wanted.Clear();

    /// <summary>挨着这一处的词，没有就是这一个字。双击用。</summary>
    public Span Word(int place)
    {
        var text = Text;
        if (text.WordAt(place) is { } word) return word;
        var end = Content(draft.Lines.LineAt(place)).End;
        return place < end ? new Span(place, Math.Min(text.After(place), end)) : Span.At(place);
    }

    /// <summary>第几行，连后面的换行一起。点行号用。</summary>
    public Span Whole(int line, int other)
    {
        var index = draft.Lines;
        return new Span(index.Start(Math.Min(line, other)), index.Range(Math.Max(line, other)).End);
    }
}
