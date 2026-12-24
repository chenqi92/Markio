using Markio.Design;
using Markio.Formulas;
using Markio.Text;

namespace Markio.Writing;

/// <summary>夹在一行字中间的一个公式。原文收着，头一个字撑开正好的宽度，公式画在那里。</summary>
/// <param name="Place">挂在第几个字上，从行首或者格子的开头算起。</param>
public sealed record Sum(int Place, string Source, MathPicture Picture, double Scale)
{
    /// <summary>两边各空一点。</summary>
    public const double Side = 2;

    public double Width => Picture.Width * Scale + 2 * Side;
    public double Rise => Picture.Ascent * Scale;
    public double Drop => Picture.Descent * Scale;
}

/// <summary>单独一段的公式、图表画成的样子。</summary>
/// <param name="IsPreview">露着原文，这是底下的样子。</param>
public sealed record Figure(Sight Sight, double Width, double Height, double Scale = 1, bool IsPreview = false)
{
    /// <summary>成片的底色里，图离两边多远。</summary>
    public const double Inset = 16;
}

public abstract record Sight
{
    private Sight() { }

    public sealed record Formula(string Source, MathPicture Picture, string? Tag) : Sight;

    public sealed record Diagram(string Source, DiagramDrawing Drawing) : Sight;

    /// <summary>正画着，先占个地方。</summary>
    public sealed record Waiting : Sight { public static readonly Waiting It = new(); }
}

/// <summary>公式和图表各占多大。</summary>
internal sealed class Figures(PageStyle page, Maths maths, Func<string, bool, DiagramState> diagram)
{
    /// <summary>这一行上画什么。画不出来的图表换成平常的代码，照原文放着。</summary>
    public (PaintLine Line, Figure? Figure) Of(PaintLine line)
    {
        if (line.Kind is not PaintKind.Drawing drawing) return (line, null);
        var room = page.Width - line.Quote * page.QuoteStep - line.Level * page.Step - (drawing.IsOpen ? 2 * Figure.Inset : 0);
        var isShown = drawing.IsOpen ? drawing.IsLast : drawing.IsFirst;
        Figure Fitted(Sight sight, double width, double height)
        {
            var scale = Math.Min(1, room / Math.Max(1, width));
            return new Figure(sight, width * scale, height * scale, scale, drawing.IsOpen);
        }
        if (!drawing.IsDiagram) return (line, isShown && maths.Of(drawing.Source, page.Size * 1.08, isDisplay: true) is var (picture, tag) ? Fitted(new Sight.Formula(drawing.Source, picture, tag), picture.Width, picture.Height) : null);
        return diagram(drawing.Source, drawing.IsOpen) switch
        {
            DiagramState.Ready { Drawing: var drawn } => (line, isShown ? Fitted(new Sight.Diagram(drawing.Source, drawn), drawn.Width, drawn.Height) : null),
            DiagramState.Loading => (line, isShown ? new Figure(Sight.Waiting.It, room, page.LineHeight * 4, IsPreview: drawing.IsOpen) : null),
            _ when drawing.IsOpen => (line, null),
            _ => (line with { Kind = drawing.IsFence ? PaintKind.Fence.It : PaintKind.Code.It, Hidden = default, Shown = default }, null),
        };
    }

    /// <summary>图上下都要空一点。印着横线的纸上占整数行。<paramref name="less"/> 是收着的几行自己占掉的。</summary>
    public double Room(Figure? figure, double less = 0)
    {
        if (figure is null) return 0;
        var height = figure.Height + (figure.IsPreview ? 2 : 1) * Math.Round(page.Size * 0.5);
        return Math.Max(0, (page.IsRuled ? Math.Ceiling(height / page.LineHeight) * page.LineHeight : Math.Ceiling(height)) - less);
    }

    /// <summary>收着的行内公式，各排成什么样。</summary>
    public List<Sum> In(PaintLine line, double room)
    {
        var all = new List<Sum>();
        foreach (var run in line.Runs)
        {
            if (run.Kind is not RunKind.Formula(var source) || !line.Hidden.ToList().Exists(it => it.Contains(run.Range.Start))) continue;
            var size = line.Kind switch { PaintKind.Heading heading => page.HeadingSize(heading.Level), PaintKind.TableHead or PaintKind.Table => page.Size * 0.94, PaintKind.Footnote => page.Size * 0.9, _ => page.Size };
            if (maths.Of(source, size * 1.05, isDisplay: false) is var (picture, _)) all.Add(new Sum(run.Range.Start - line.Range.Start, source, picture, Math.Min(1, (room - 2 * Sum.Side) / Math.Max(1, picture.Width))));
        }
        return all;
    }

    /// <summary>撑地方的那个字：小得看不见，后面空出公式那么宽。</summary>
    public static TextLook Holder(TextLook ground, Sum sum, Tone paper) => ground with { Size = HolderSize, Ink = paper, Weight = 400, Spacing = Math.Max(0, sum.Width - HolderSize * 0.6), IsHidden = false, IsLeaning = false, IsStruck = false };

    private const double HolderSize = 2;
}

/// <summary>夹着公式的一格折成几行。系统的文字块里放不进别的东西，只好自己折。</summary>
/// <param name="Line">一行多高。有高的公式就高一点。</param>
public sealed record CellFlow(IReadOnlyList<CellFlow.Piece> Pieces, int Lines, double Line, double Baseline)
{
    /// <param name="Range">格子里的哪几个字。</param>
    /// <param name="Sum">是公式的话。</param>
    public readonly record struct Piece(Span Range, int Row, double Left, Sum? Sum);

    public double Height => Lines * Line;

    /// <summary>这一行里有没有夹着公式的格子。</summary>
    public static bool Needs(IReadOnlyList<Cell> cells) => cells.Any(it => it.Maths.Count > 0);

    private const string Closing = "，。、；：！？）》」』】〉”’,.;:!?)]}";

    /// <param name="line">平常一行多高。</param>
    public static CellFlow Of(Cell cell, IRuler ruler, double width, double line)
    {
        var tokens = new List<(Span Range, double Width, Sum? Sum)>();
        foreach (var range in Tokens(cell))
        {
            var sum = cell.Maths.ToList().Find(it => it.Place == range.Start);
            tokens.Add((range, sum?.Width ?? ruler.Width(cell.Words[range.Start..range.End], Mixer.Cut(cell.Runs, range, default)), sum));
        }
        var (rise, drop) = (cell.Maths.Count == 0 ? 0 : cell.Maths.ToList().Max(it => it.Rise), cell.Maths.Count == 0 ? 0 : cell.Maths.ToList().Max(it => it.Drop));
        var size = cell.Runs.Count > 0 ? cell.Runs.ToList().Max(it => it.Look.Size) : line / 1.6;
        var usual = Math.Round(line / 2 + PageStyle.Middle(size));
        var baseline = Math.Max(usual, Math.Ceiling(rise + 2));
        var tall = Math.Ceiling(baseline + Math.Max(line - usual, drop + 2));
        var rows = new List<List<(Span Range, double Left, double Width, Sum? Sum)>> { new() };
        var x = 0.0;
        foreach (var (range, wide, sum) in tokens)
        {
            // 收尾的标点不放在行首，宁可伸出去一点。
            if (x > 0 && x + wide > width && !Closing.Contains(cell.Words[range.Start]))
            {
                rows.Add([]);
                x = 0;
            }
            // 折过来的空格不占地方。
            if (x == 0 && rows.Count > 1 && string.IsNullOrWhiteSpace(cell.Words[range.Start..range.End])) continue;
            rows[^1].Add((range, x, wide, sum));
            x += wide;
        }
        var pieces = new List<Piece>();
        for (var row = 0; row < rows.Count; row++)
        {
            var slack = rows[row].Count == 0 ? 0 : Math.Max(0, width - rows[row][^1].Left - rows[row][^1].Width);
            var shift = cell.Align switch { CellAlign.Center => slack / 2, CellAlign.End => slack, _ => 0 };
            foreach (var (range, left, _, sum) in rows[row])
            {
                // 挨着的几个字并成一段画，字距才和别处一样。
                if (sum is null && pieces.Count > 0 && pieces[^1] is { Sum: null } last && last.Row == row && last.Range.End == range.Start) pieces[^1] = last with { Range = last.Range with { End = range.End } };
                else pieces.Add(new Piece(range, row, left + shift, sum));
            }
        }
        return new CellFlow(pieces, rows.Count, tall, baseline);
    }

    /// <summary>能折行的地方断开：汉字一个一段，西文一个词一段，公式自己一段。收着的不算。</summary>
    private static IEnumerable<Span> Tokens(Cell cell)
    {
        var from = -1;
        for (var at = 0; at < cell.Words.Length; at++)
        {
            var isHidden = cell.Runs.ToList().Exists(it => it.Look.IsHidden && it.Range.Contains(at));
            var isSum = cell.Maths.ToList().Exists(it => it.Place == at);
            var unit = cell.Words[at];
            var isAlone = isSum || unit >= '\u2E80' && !char.IsSurrogate(unit) || unit == ' ';
            if ((isHidden || isAlone) && from >= 0)
            {
                yield return new Span(from, at);
                from = -1;
            }
            if (isHidden) continue;
            if (isAlone) yield return new Span(at, at + 1);
            else if (from < 0) from = at;
        }
        if (from >= 0) yield return new Span(from, cell.Words.Length);
    }
}
