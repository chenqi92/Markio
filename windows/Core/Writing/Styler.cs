using Markio.Design;
using Markio.Text;

namespace Markio.Writing;

/// <summary>量字有多宽、折了行有多高。界面那边用系统的排版来量。</summary>
public interface IRuler
{
    double Width(string words, Values<Dressed> runs);

    /// <param name="line">一行多高。</param>
    double Height(string words, Values<Dressed> runs, double width, double line);
}

/// <summary>把“这一行是什么”变成字体、颜色和行距。原文一个字都不动。</summary>
/// <param name="picture">图有多大。还没取到的先占一点地方。</param>
/// <param name="diagram">图表画好了没有。给的是原文，和光标在不在里面。</param>
public sealed class Styler(PageStyle page, IRuler ruler, Func<string, Picture> picture, Maths maths, Func<string, bool, DiagramState> diagram)
{
    private readonly Tables tables = new(page, ruler);
    private readonly Figures figures = new(page, maths, diagram);

    /// <summary>重涂这几行，返回哪些行换了样子。<paramref name="caret"/> 在放不下的表格里时，那一行露出原文来改。</summary>
    public SortedSet<int> Lay(IReadOnlyList<PaintLine> lines, Sheet sheet, string text, Span caret)
    {
        var changed = new SortedSet<int>();
        var touched = new List<int>(lines.Count);
        foreach (var line in lines)
        {
            var at = sheet.At(line.Range.Start);
            touched.Add(at);
            var row = sheet.Rows[at];
            row.Plain = Lay(line, text.Substring(row.Start, row.Length));
            Put(sheet, at, row.Plain, changed);
        }
        Join(touched, sheet, changed);
        var last = -1;
        // 上下挨着的也看：末一行不再是表格了，剩下的几行要重新对齐。
        foreach (var at in touched.SelectMany(it => (int[])[it - 1, it, it + 1]))
        {
            if (at <= last || at >= sheet.Rows.Count || sheet.Rows[at].Look.Block is not Block.Table) continue;
            var whole = Whole(sheet, at);
            last = whole.Last;
            tables.Align(sheet, whole.First, whole.Last, text, caret, (row, look) => Put(sheet, row, look, changed));
        }
        return changed;
    }

    /// <summary>光标进出了放不下的表格的某一行。</summary>
    public void Reopen(int place, Sheet sheet, string text, Span caret, SortedSet<int> changed)
    {
        var at = sheet.At(place);
        if (!sheet.Rows[at].Look.IsWrapped) return;
        var (first, last) = Whole(sheet, at);
        tables.Align(sheet, first, last, text, caret, (row, look) => Put(sheet, row, look, changed));
    }

    /// <summary>图取来了，用到它的几行照真正的大小重排。</summary>
    public SortedSet<int> Fit(string target, Sheet sheet)
    {
        var changed = new SortedSet<int>();
        for (var at = 0; at < sheet.Rows.Count; at++)
        {
            if (sheet.Rows[at].Look is not { Picture: { } old } look || old.Target != target) continue;
            var now = Pictures.ApplyRequestedWidth(picture(target), old.RequestedWidth, page.Width) with { Label = old.Label };
            Put(sheet, at, look with { Picture = now, Above = Room(now) }, changed);
        }
        return changed;
    }

    private static void Put(Sheet sheet, int at, LineLook look, SortedSet<int> changed)
    {
        // 就算样子没变，字也可能是刚打进来的，还带着旁边的样子。
        sheet.Rows[at].Look = look;
        changed.Add(at);
    }

    private static (int First, int Last) Whole(Sheet sheet, int at)
    {
        var (first, last) = (at, at);
        while (first > 0 && sheet.Rows[first - 1].Look.Block is Block.Table) first--;
        while (last + 1 < sheet.Rows.Count && sheet.Rows[last + 1].Look.Block is Block.Table) last++;
        return (first, last);
    }

    // 一行

    /// <summary><paramref name="words"/> 是这一行的原文，含换行符。</summary>
    private LineLook Lay(PaintLine line, string words)
    {
        (line, var figure) = figures.Of(line);
        var from = line.Range.Start;
        var tail = words.EndsWith('\n') ? words.Length - 1 : words.Length;
        var hidden = line.Hidden.Select(it => it.Shifted(-from)).ToList();
        var isFolded = tail > 0 && hidden is [var only] && only == new Span(0, tail);
        if (line.Kind is PaintKind.Drawing drawing) isFolded = !drawing.IsOpen;
        var ground = new Grounds(page, picture, figures).Of(line, isFolded, figure);
        var edge = line.Quote * page.QuoteStep + line.Level * page.Step;
        var ink = line.Bullet?.Kind is BulletKind.Task { IsDone: true } ? page[Use.Ink3] : ground.Text.Ink;
        var baseline = Math.Round(ground.Look.Height / 2 + PageStyle.Middle(ground.Text.Size));
        // 字站在线上，大字也不压着线。
        if (page.IsRuled) baseline = Math.Min(baseline, ground.Look.Height - page.LineHeight / 6 - ground.Text.Size * 0.2);
        var (sums, height) = (figures.In(line, page.Width - ground.Look.Indent - edge), ground.Look.Height);
        if (sums.Count > 0)
        {
            // 有一行里放不下的高公式，这一段的行都高一点。
            var (above, below) = (Math.Max(0, sums.Max(it => it.Rise) + 2 - baseline), Math.Max(0, sums.Max(it => it.Drop) + 2 - height + baseline));
            if (above + below > 0)
            {
                var taller = page.IsRuled ? Math.Ceiling((above + below) / page.LineHeight) * page.LineHeight : Math.Ceiling(above + below);
                (height, baseline) = (height + taller, baseline + Math.Round(taller - below));
            }
        }
        var text = ground.Text with { Ink = ink };
        var runs = new Runs(page, text, tail);
        foreach (var run in line.Runs) runs.Add(run.Kind, Inner(run.Range.Shifted(-from), hidden), words);
        runs.UnderlineHtml(words);
        foreach (var mark in line.Shown) runs.Mixer.Add(mark.Shifted(-from), look => look with { Ink = page[Use.Syn] });
        foreach (var mark in hidden) runs.Mixer.Hide(mark);
        if (line.Bullet is { } bullet) runs.Mixer.Hide(bullet.Range.Shifted(-from));
        if (ground.IsProse)
        {
            // 表格里隔着竖线的两格不算挨着。
            var skip = hidden.Concat(line.Bullet is { } own ? [own.Range.Shifted(-from)] : []).OrderBy(it => it.Start).ToList();
            foreach (var part in line.Cells.Count > 0 ? line.Cells.Select(it => it.Range.Shifted(-from)) : [new Span(0, tail)]) runs.Space(part, skip, words);
        }
        foreach (var sum in sums) runs.Mixer.Add(new Span(sum.Place, sum.Place + 1), _ => Figures.Holder(text, sum, page[Use.Page]));
        var mixed = runs.Mixer.Mix(text);
        return ground.Look with
        {
            Kind = line.Kind, Quote = line.Quote, IsFolded = isFolded, Edge = edge, Indent = ground.Look.Indent + edge, Height = height, Baseline = baseline, Text = text, Maths = [.. sums],
            Runs = mixed, Washes = [.. runs.Washes], Dots = [.. runs.Dots], Leads = [.. runs.Leads],
            Bullet = line.Bullet?.Kind switch
            {
                BulletKind.Dot => new Bullet.Dot(line.Level),
                BulletKind.Number => new Bullet.Number(words[(line.Bullet.Range.Start - from)..(line.Bullet.Range.End - from)].Trim()),
                BulletKind.Task task => new Bullet.Task(task.IsDone),
                _ => null,
            },
            Cells = [.. line.Cells.Select(it => it.Range.Shifted(-from)).Zip(line.Cells, (range, cell) =>
                new Cell(range, cell.Align, words[range.Start..range.End], Mixer.Cut(mixed, range, text))
                {
                    Maths = [.. sums.Where(it => range.Contains(it.Place)).Select(it => it with { Place = it.Place - range.Start })],
                })],
        };
    }

    internal static double Room(Picture picture, PageStyle page) => picture switch
    {
        { Height: <= 0 } => 0,
        { Label: "" } or { IsInk: true } => picture.Height + 4,
        _ => picture.Height + page.LineHeight,
    };

    private double Room(Picture picture) => Room(picture, page);

    /// <summary>去掉两头收起来的标记，底色、圆点只落在看得见的字上。</summary>
    private static Span Inner(Span range, List<Span> hidden)
    {
        var start = hidden.FindIndex(it => it.Start == range.Start) is >= 0 and var first ? hidden[first].End : range.Start;
        var end = hidden.FindLastIndex(it => it.End == range.End) is >= 0 and var last ? hidden[last].Start : range.End;
        return start <= end ? new Span(start, end) : range;
    }

    // 连成一片的几行

    /// <summary>重涂过的几行和上下相邻的行是不是同一片，决定圆角、竖线和外边的线画在哪里。</summary>
    private void Join(List<int> starts, Sheet sheet, SortedSet<int> changed)
    {
        var touched = new SortedSet<int>();
        foreach (var start in starts)
        {
            var at = start;
            Settle(at, sheet, changed);
            touched.Add(at);
            // 提示块的头一行变了，下面几行跟着变。
            do
            {
                at++;
                touched.Add(at);
            } while (Settle(at, sheet, changed));
        }
        foreach (var at in touched.SelectMany(it => (int[])[it - 1, it]).Distinct().ToList()) Edge(at, sheet, changed);
    }

    /// <summary>引用里的一行，要看上面才知道是不是在提示块里。返回有没有变。</summary>
    private bool Settle(int at, Sheet sheet, SortedSet<int> changed)
    {
        if (at >= sheet.Rows.Count || sheet.Rows[at].Look is not { Quote: > 0, Kind: not PaintKind.Callout, Block: Block.Quote or Block.Callout } own) return false;
        var block = at > 0 && sheet.Rows[at - 1].Look is { Block: Block.Callout above, Quote: var quote } && quote == own.Quote ? (Block)above : Block.Quote.It;
        if (block == own.Block) return false;
        Put(sheet, at, own with { Block = block, Pad = Grounds.Pad(block, page) }, changed);
        return true;
    }

    private static void Edge(int at, Sheet sheet, SortedSet<int> changed)
    {
        if (at < 0 || at >= sheet.Rows.Count || sheet.Rows[at].Look is not { Block: not null } own) return;
        bool IsSame(int other) => other >= 0 && other < sheet.Rows.Count && sheet.Rows[other].Look is var look && look.Block == own.Block && look.Quote == own.Quote;
        var isFirst = own.Kind is PaintKind.Callout || !IsSame(at - 1);
        var isLast = !IsSame(at + 1) || sheet.Rows[at + 1].Look.Kind is PaintKind.Callout;
        if (isFirst != own.IsFirst || isLast != own.IsLast) Put(sheet, at, own with { IsFirst = isFirst, IsLast = isLast }, changed);
    }
}
