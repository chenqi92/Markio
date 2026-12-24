using static Markio.Text.Ascii;
using static Markio.Text.CaretAction;

namespace Markio.Text;

/// <summary>一篇里的几个光标。从前往后排，互不重叠，至少有一个。做一个动作就换一份新的。</summary>
public sealed class Carets : IEquatable<Carets>
{
    /// <param name="Anchor">选区不动的那一头。</param>
    /// <param name="Head">光标。</param>
    public readonly record struct Caret(int Anchor, int Head)
    {
        /// <summary>上下走的时候原本在第几列，经过短的一行也还记得。</summary>
        internal int? Column { get; init; }

        public Span Range => new(Math.Min(Anchor, Head), Math.Max(Anchor, Head));

        public static Caret Over(Span range) => new(range.Start, range.End);
    }

    /// <summary>从光标挨着的词选起的，接着找的也得是整个词。</summary>
    private readonly bool isWord;

    public Values<Caret> All { get; }

    /// <summary>最后加上的是第几个。画面跟着它走，回到一个时留下它。</summary>
    public int Main { get; }

    /// <summary>光标在每一段的末尾。</summary>
    public Carets(IEnumerable<Span> ranges) : this(ranges.Select(Caret.Over)) { }

    /// <param name="main">不说就是最后一个。</param>
    public Carets(IEnumerable<Caret> carets, int? main = null) : this([.. carets], main, isWord: false) { }

    public static Carets At(int place) => new([new Caret(place, place)]);

    /// <summary>排好，碰到一起的并成一个：重叠的、光标正好贴着选区的。</summary>
    private Carets(List<Caret> carets, int? main, bool isWord)
    {
        this.isWord = isWord;
        if (carets.Count == 0) carets = [default];
        var (output, own, wanted) = (new List<Caret>(carets.Count), 0, main ?? carets.Count - 1);
        foreach (var index in Sorted(carets))
        {
            var (caret, range) = (carets[index], carets[index].Range);
            if (output.Count > 0 && output[^1] is var before && before.Range is var last && (range.Start < last.End || range.Start == last.End && (range.IsEmpty || last.IsEmpty)))
            {
                var (end, isBackward) = (Math.Max(last.End, range.End), before.Head < before.Anchor || caret.Head < caret.Anchor);
                output[^1] = (isBackward ? new Caret(end, last.Start) : new Caret(last.Start, end)) with { Column = last == range ? caret.Column : null };
            }
            else output.Add(caret);
            if (index == wanted) own = output.Count - 1;
        }
        (All, Main) = ([.. output], own);
    }

    private static IEnumerable<int> Sorted(List<Caret> carets)
    {
        var (order, isSorted) = (Enumerable.Range(0, carets.Count), true);
        for (var at = 1; at < carets.Count && isSorted; at++) isSorted = Compare(at - 1, at) <= 0;
        return isSorted ? order : order.Order(Comparer<int>.Create(Compare));

        int Compare(int one, int other)
        {
            var (a, b) = (carets[one].Range, carets[other].Range);
            return a.Start != b.Start ? a.Start - b.Start : a.End - b.End;
        }
    }

    public Values<Span> Ranges
    {
        get
        {
            var ranges = new Span[All.Count];
            for (var at = 0; at < ranges.Length; at++) ranges[at] = All[at].Range;
            return new Values<Span>(ranges);
        }
    }

    /// <summary>选中的字，几段的一段一行，拷贝时用。</summary>
    public string Words(string text) => string.Join('\n', All.Select(it => it.Range).Where(it => !it.IsEmpty && it.End <= text.Length).Select(it => text[it.Start..it.End]));

    /// <summary>文字在别处改短了，留着的光标不能出界。</summary>
    internal Carets Clamped(int count) =>
        All[^1].Range.End <= count ? this : new Carets(All.Select(it => new Caret(Math.Min(it.Anchor, count), Math.Min(it.Head, count))), Main);

    public bool Equals(Carets? other) => other is not null && Main == other.Main && All == other.All;

    public override bool Equals(object? other) => Equals(other as Carets);

    public override int GetHashCode() => HashCode.Combine(Main, All);

    // 做一件事

    /// <summary>做一个动作：要改哪里，和做完以后的光标。只挪光标的没有要改的。</summary>
    /// <param name="language">文件的扩展名或者语言的名字。</param>
    public (TextChange Change, Carets Carets) Act(CaretAction action, string text, string? language = null)
    {
        var (edits, after) = Clamped(text.Length).Act(action, new Units(text), new Source(language), () => new LineIndex(text));
        edits.Reverse();
        return (new TextChange([.. edits], after.Ranges), after);
    }

    /// <summary>要改的从前往后排。行号用到才算。</summary>
    internal (List<TextEdit> Edits, Carets After) Act(CaretAction action, Units text, Source source, Func<LineIndex> lines)
    {
        switch (action)
        {
            case Move move: return ([], new Carets([.. All.Select(it => Moved(it, move.Step, text, isSelecting: false))], Main, false));
            case Select select: return ([], new Carets([.. All.Select(it => Moved(it, select.Step, text, isSelecting: true))], Main, false));
            case CaretAction.Type typed: return Put(All.Select(it => source.Type(typed.Words, it, text)));
            case Paste paste: return Put(Pasted(paste.Words, text));
            case Delete delete: return Put(All.Select(it => new Swap(it.Range.IsEmpty ? Reach(it.Head, delete.Step, text) : it.Range, "")));
            case Box box: return ([], Boxed(text, lines(), box));
        }
        switch (((Plain)action).Action)
        {
            case PlainAction.Enter:
                var newline = text.Newline;
                return Put(All.Select(it => source.Enter(it.Range, text, newline)));
            case PlainAction.Tab: return Shift(text, isDeeper: true);
            case PlainAction.BackTab: return Shift(text, isDeeper: false);
            case PlainAction.AddAbove: return ([], Added(CaretStep.Up, text));
            case PlainAction.AddBelow: return ([], Added(CaretStep.Down, text));
            case PlainAction.Next: return ([], Found(isWhole: false, text));
            case PlainAction.All: return ([], Found(isWhole: true, text));
            case PlainAction.Split:
                var (parts, own) = (new List<Caret>(), 0);
                for (var at = 0; at < All.Count; at++)
                {
                    parts.AddRange(LinesOf(All[at], text));
                    if (at == Main) own = parts.Count - 1;
                }
                return ([], new Carets(parts, own));
            case PlainAction.Single: return ([], new Carets([All.Count > 1 ? All[Main] : new Caret(All[Main].Head, All[Main].Head)]));
            case PlainAction.Everything: return ([], new Carets([new Caret(0, text.Count)]));
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    // 改

    /// <summary>一个光标要换掉的一段，和改完以后它在新字里的哪里。</summary>
    internal readonly record struct Swap(Span Range, string Text, int Anchor, int Head)
    {
        /// <summary>光标停在新字后面。</summary>
        public Swap(Span range, string text) : this(range, text, text.Length, text.Length) { }
    }

    /// <summary>从前往后一处一处换。两个光标要删的叠在一起，就当一处删。</summary>
    private (List<TextEdit>, Carets) Put(IEnumerable<Swap> swaps)
    {
        var (tidy, own, index) = (new List<Swap>(All.Count), 0, 0);
        foreach (var one in swaps)
        {
            var swap = one;
            // 往前删的一段，可能把前面好几处都盖住了。
            while (tidy.Count > 0 && tidy[^1].Range is var last && swap.Range.Start < last.End)
            {
                swap = swap with { Range = new Span(Math.Min(last.Start, swap.Range.Start), Math.Max(last.End, swap.Range.End)) };
                tidy.RemoveAt(tidy.Count - 1);
            }
            tidy.Add(swap);
            own = index++ == Main ? tidy.Count - 1 : Math.Min(own, tidy.Count - 1);
        }
        var (edits, carets, shift) = (new List<TextEdit>(tidy.Count), new List<Caret>(tidy.Count), 0);
        foreach (var swap in tidy)
        {
            var start = swap.Range.Start + shift;
            shift += swap.Text.Length - swap.Range.Length;
            carets.Add(new Caret(start + swap.Anchor, start + swap.Head));
            if (!swap.Range.IsEmpty || swap.Text.Length > 0) edits.Add(new TextEdit(swap.Range, swap.Text));
        }
        return (edits, new Carets(carets, own));
    }

    private IEnumerable<Swap> Pasted(string words, Units text)
    {
        var plain = words.EvenLines();
        var lines = plain.Split('\n');
        if (lines is [_, .., ""]) lines = lines[..^1];
        if (All.Count > 1 && lines.Length == All.Count) return All.Zip(lines, (caret, line) => new Swap(caret.Range, line));
        var whole = plain.Replace("\n", text.Newline, StringComparison.Ordinal);
        return All.Select(it => new Swap(it.Range, whole));
    }

    private (List<TextEdit>, Carets) Shift(Units text, bool isDeeper)
    {
        var unit = Source.Unit(All[0].Head, text);
        if (isDeeper && All.All(it => text.LineEnd(it.Range.Start) >= it.Range.End))
        {
            return Put(All.Select(it => new Swap(it.Range, unit == "\t" ? unit : new string(' ', unit.Length - text.Column(it.Range.Start, text.LineStart(it.Range.Start)) % unit.Length))));
        }
        var edits = new List<TextEdit>();
        foreach (var start in Touched(Ranges, text))
        {
            var inner = text.SkipBlanks(start, text.LineEnd(start));
            if (isDeeper)
            {
                if (inner < text.Count && !IsNewline(text[inner])) edits.Add(new TextEdit(Span.At(start), unit));
            }
            else if (inner > start)
            {
                var width = text[start] == '\t' ? 1 : Math.Min(text.Run(' ', start), unit == "\t" ? Units.Tab : unit.Length);
                edits.Add(new TextEdit(new Span(start, start + width), ""));
            }
        }
        // 改的不是光标那里，光标跟着原来的字走。
        var trail = new Trail(edits);
        return (edits, new Carets(All.Select(it => new Caret(trail.Place(it.Anchor), trail.Place(it.Head))), Main));
    }

    /// <summary>碰到的几行各从哪里开始。选到下一行开头为止的，不算碰到下一行。</summary>
    internal static List<int> Touched(Values<Span> ranges, Units text)
    {
        var starts = new List<int>();
        foreach (var range in ranges)
        {
            for (var start = (int?)text.LineStart(range.Start); start is { } line;)
            {
                if (starts.Count == 0 || line > starts[^1]) starts.Add(line);
                start = text.LineAfter(text.LineEnd(line)) is { } next && next < range.End ? next : null;
            }
        }
        return starts;
    }

    // 走

    private static Caret Moved(Caret caret, CaretStep step, Units text, bool isSelecting)
    {
        var (range, head) = (caret.Range, caret.Head);
        if (!isSelecting && !range.IsEmpty)
        {
            if (step is CaretStep.Left or CaretStep.Right) return step == CaretStep.Left ? new Caret(range.Start, range.Start) : new Caret(range.End, range.End);
            head = step switch { CaretStep.Up => range.Start, CaretStep.Down => range.End, _ => head };
        }
        int? column = null;
        if (step is CaretStep.Up or CaretStep.Down)
        {
            var start = text.LineStart(head);
            column = caret.Column ?? text.Column(head, start);
            head = Beside(start, step, column.Value, text) ?? (step == CaretStep.Up ? 0 : text.Count);
        }
        else head = PlaceOf(head, step, text);
        return new Caret(isSelecting ? caret.Anchor : head, head) { Column = column };
    }

    /// <summary>上一行、下一行的这一列在哪里。没有这一行就是空的。</summary>
    private static int? Beside(int start, CaretStep step, int column, Units text)
    {
        var line = step == CaretStep.Up ? start > 0 ? text.LineStart(text.Before(start)) : null : text.LineAfter(text.LineEnd(start));
        return line is { } there ? text.PlaceOf(column, there, text.LineEnd(there)) : null;
    }

    private static int PlaceOf(int at, CaretStep step, Units text)
    {
        switch (step)
        {
            case CaretStep.Left: return text.Before(at);
            case CaretStep.Right: return text.After(at);
            case CaretStep.WordLeft: return text.WordBefore(at);
            case CaretStep.WordRight: return text.WordAfter(at);
            case CaretStep.LineStart:
                // 先到缩进后面，已经在那里就到最前面。
                var start = text.LineStart(at);
                var inner = text.SkipBlanks(start, text.LineEnd(start));
                return at == inner ? start : inner;
            case CaretStep.LineEnd: return text.LineEnd(at);
            case CaretStep.Top or CaretStep.Up: return 0;
            default: return text.Count;
        }
    }

    /// <summary>从光标往那边删，删掉哪一段。</summary>
    private static Span Reach(int at, CaretStep step, Units text)
    {
        if (step == CaretStep.Left && Source.IsPair(at, text)) return new Span(at - 1, at + 1);
        var end = step switch
        {
            CaretStep.LineStart => text.IsLineStart(at) ? text.Before(at) : text.LineStart(at),
            CaretStep.LineEnd => text.LineEnd(at) == at ? text.After(at) : text.LineEnd(at),
            _ => PlaceOf(at, step, text),
        };
        return new Span(Math.Min(at, end), Math.Max(at, end));
    }

    // 加几个

    private Carets Added(CaretStep step, Units text)
    {
        var (output, own) = (All.ToList(), Main);
        for (var index = 0; index < All.Count; index++)
        {
            var caret = All[index];
            var start = text.LineStart(caret.Head);
            var column = caret.Column ?? text.Column(caret.Head, start);
            output[index] = caret with { Column = column };
            if (Beside(start, step, column, text) is not { } head) continue;
            var (line, anchor) = (text.LineStart(caret.Anchor), head);
            if (!caret.Range.IsEmpty) anchor = Beside(line, step, text.Column(caret.Anchor, line), text) ?? head;
            output.Add(new Caret(anchor, head) { Column = column });
            // 往下加的画面跟着最下面那个，往上加的跟着最上面那个。
            if (step == CaretStep.Down || own < All.Count) own = output.Count - 1;
        }
        return new Carets(output, own);
    }

    private static IEnumerable<Caret> LinesOf(Caret caret, Units text)
    {
        var range = caret.Range;
        if (text.LineEnd(range.Start) >= range.End) return [caret];
        return Touched([range], text).Select(start =>
        {
            var (from, to) = (Math.Max(start, range.Start), Math.Min(text.LineEnd(start), range.End));
            return caret.Head < caret.Anchor ? new Caret(to, from) : new Caret(from, to);
        });
    }

    /// <summary>两个角之间，每一行的这几列。不够长的行跳过。</summary>
    private static Carets Boxed(Units text, LineIndex lines, Box box)
    {
        var last = lines.Count - 1;
        var (first, goal, output) = (Math.Clamp(box.Line, 0, last), Math.Clamp(box.ToLine, 0, last), new List<Caret>());
        for (var line = first; ; line += goal > first ? 1 : -1)
        {
            var start = lines.Start(line);
            var end = text.LineEnd(start);
            // 左边那一列够不到的不要。
            if (text.Column(end, start) >= Math.Min(box.Column, box.ToColumn)) output.Add(new Caret(text.PlaceOf(box.Column, start, end), text.PlaceOf(box.ToColumn, start, end)));
            if (line == goal) break;
        }
        return output.Count > 0 ? new Carets(output) : At(text.LineEnd(lines.Start(goal)));
    }

    // 一样的

    private Carets Found(bool isWhole, Units text)
    {
        var words = All.Select(it => it.Range.IsEmpty && text.WordAt(it.Head) is { } word ? Caret.Over(word) : it).ToList();
        var now = this;
        if (!words.SequenceEqual(All))
        {
            now = new Carets(words, Main, isWord: All[Main].Range.IsEmpty);
            if (!isWhole) return now;
        }
        var own = now.All[now.Main];
        if (own.Range.IsEmpty) return now;
        var finder = new Finder(new Query(text.Text(own.Range), IsCaseSensitive: true, IsWholeWord: now.isWord));
        var units = text.Slice(0, text.Count);
        // 只在还没选上的几段里找。从最后加的那个往后，到底了绕回来。
        if (isWhole)
        {
            var hits = finder.All(units, [new Span(0, own.Range.Start), new Span(own.Range.End, text.Count)]);
            return new Carets([.. hits.Select(it => Caret.Over(it.Range)), own], hits.Count, now.isWord);
        }
        var gaps = new List<Span>();
        for (var at = 0; at <= now.All.Count; at++) gaps.Add(new Span(at > 0 ? now.All[at - 1].Range.End : 0, at < now.All.Count ? now.All[at].Range.Start : text.Count));
        gaps = [.. gaps.Skip(now.Main + 1), .. gaps.Take(now.Main + 1)];
        return finder.All(units, gaps, most: 1) is [var next] ? new Carets([.. now.All, Caret.Over(next.Range)], now.All.Count, now.isWord) : now;
    }
}

/// <summary>改完以后，原来在一处的光标到了哪里。正好插在光标上的，光标在新字后面。</summary>
internal sealed class Trail
{
    private readonly IReadOnlyList<TextEdit> edits;

    /// <summary>每一处前面一共多了几个字，最后多一个总数。</summary>
    private readonly int[] shifts;

    /// <param name="edits">从前往后排，互不重叠。</param>
    public Trail(IReadOnlyList<TextEdit> edits)
    {
        this.edits = edits;
        shifts = new int[edits.Count + 1];
        for (var at = 0; at < edits.Count; at++) shifts[at + 1] = shifts[at] + edits[at].Text.Length - edits[at].Range.Length;
    }

    public int Place(int at)
    {
        var next = Finder.FirstPast(edits, it => it.Range.End > at);
        if (next == edits.Count || edits[next].Range.Start >= at) return at + shifts[next];
        return edits[next].Range.Start + shifts[next] + edits[next].Text.Length;
    }

    public Span Place(Span range) => new(Place(range.Start), Math.Max(Place(range.Start), Place(range.End)));
}
