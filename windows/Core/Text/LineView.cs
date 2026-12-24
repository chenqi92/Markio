namespace Markio.Text;

/// <summary>屏幕上的一行。位置按整篇算，用到时才加上去，不用每一行都抄一份。</summary>
/// <param name="block">所在的那一块从哪里开始。</param>
/// <param name="isGap">只是隔开上下两段的空行。</param>
internal readonly struct LineView(Look.Row[] rows, int index, int block, bool isGap)
{
    public ref readonly Look.Row Row => ref rows[index];

    public bool IsGap => isGap;

    public int Block => block;

    public int Start => block + Row.Start;

    /// <summary>引用、列表的记号过去以后，内容从哪里开始。</summary>
    public int Inner => block + Row.Inner;

    /// <summary>不含换行符。</summary>
    public int Tail => block + Row.End;

    /// <summary>含换行符。</summary>
    public int End => Start + Row.Length;

    public PaintKind Kind => isGap ? PaintKind.Gap.It : Row.Kind;

    public int Quote => Row.Quote;

    public int Level => Row.Level;

    public PaintBullet? Bullet => Row.ShiftedBullet(Start);

    public Span[] Cells
    {
        get
        {
            var (cells, start) = (new Span[Row.Cells.Count], Start);
            for (var at = 0; at < cells.Length; at++) cells[at] = Row.Cells[at].Range.Shifted(start);
            return cells;
        }
    }

    public PaintRun[] Runs
    {
        get
        {
            var (runs, start) = (Row.Runs.All.ToArray(), Start);
            for (var at = 0; at < runs.Length; at++) runs[at] = runs[at] with { Range = runs[at].Range.Shifted(start) };
            return runs;
        }
    }

    public bool IsHeading => Row.Kind is PaintKind.Heading;

    /// <summary>正文是原样照抄的，里面的记号不当记号。</summary>
    public bool IsVerbatim => Row.Kind is PaintKind.Code or PaintKind.Credential or PaintKind.Fence or PaintKind.Front or PaintKind.Html or PaintKind.Math or PaintKind.Drawing;

    public bool IsTable => Row.Kind is PaintKind.TableHead or PaintKind.TableRule or PaintKind.Table;

    public bool IsBlank => Row.IsBlank;

    /// <summary>这段标记露不露出来。选了一大段时只看两头：全选不该让整篇的标记一起冒出来。</summary>
    public bool Shows(in Look.Mark mark, Span? select) =>
        select is { } it && (IsNear(mark, it.Start - block) || IsNear(mark, it.End - block));

    private bool Shows(Span? select)
    {
        foreach (ref readonly var mark in Row.Marks.All) if (Shows(mark, select)) return true;
        return false;
    }

    private static bool IsNear(in Look.Mark mark, int place) => mark.From <= place && place <= mark.To;

    /// <summary>和另一次的这一行，画出来是不是一样。</summary>
    public bool Matches(in LineView other, Span? select, Span? otherSelect)
    {
        if (isGap != other.IsGap || Row.Marks.Count != other.Row.Marks.Count || !Row.Resembles(other.Row)) return false;
        for (var at = 0; at < Row.Marks.Count; at++)
        {
            var (mark, twin) = (Row.Marks[at], other.Row.Marks[at]);
            if (mark.Start != twin.Start || mark.End != twin.End || Shows(mark, select) != other.Shows(twin, otherSelect)) return false;
        }
        return true;
    }

    public PaintLine Draw(Span? select)
    {
        int hiddenCount = 0, shownCount = 0;
        Span<Span> hidden = Row.Marks.Count <= 32 ? stackalloc Span[Row.Marks.Count] : new Span[Row.Marks.Count];
        Span<Span> shown = Row.Marks.Count <= 32 ? stackalloc Span[Row.Marks.Count] : new Span[Row.Marks.Count];
        foreach (ref readonly var mark in Row.Marks.All)
        {
            if (mark.Start == mark.End) continue;
            var range = new Span(Start + mark.Start, Start + mark.End);
            if (Shows(mark, select)) Join(shown, ref shownCount, range);
            else Join(hidden, ref hiddenCount, range);
        }
        // 空着的一行没有东西可收，要问整块碰没碰着，不看露出来几段。
        return Row.Drawn(Start, isGap, Shows(select), Values.Create<Span>(hidden[..hiddenCount]), Values.Create<Span>(shown[..shownCount]));
    }

    /// <summary>挨着的几段接成一段。</summary>
    private static void Join(Span<Span> ranges, ref int count, Span next)
    {
        if (count > 0 && ranges[count - 1].End >= next.Start) ranges[count - 1] = new Span(ranges[count - 1].Start, Math.Max(ranges[count - 1].End, next.End));
        else ranges[count++] = next;
    }
}
