using Markio.Design;
using Markio.Text;

namespace Markio.Writing;

/// <summary>表格：每一栏对齐。放得下的靠格子前面那个字把下一格推到位，放不下的每一格自己折行。</summary>
internal sealed class Tables(PageStyle page, IRuler ruler)
{
    private readonly record struct Line(int At, LineLook Look, List<double> Widths);

    public void Align(Sheet sheet, int first, int last, string text, Span caret, Action<int, LineLook> put)
    {
        var lines = new List<Line>();
        for (var at = first; at <= last; at++)
        {
            var (plain, now) = (sheet.Rows[at].Plain, sheet.Rows[at].Look);
            if (plain is { Cells.Count: > 0 } && plain with { IsFirst = now.IsFirst, IsLast = now.IsLast, Block = now.Block } is var look) lines.Add(new Line(at, look, [.. look.Cells.Select(it => ruler.Width(it.Words, it.Runs))]));
        }
        if (lines.Count == 0) return;
        var gap = Math.Round(page.Size * 1.4);
        var columns = Enumerable.Range(0, lines.Max(it => it.Widths.Count)).Select(column => lines.Max(it => it.Widths.ElementAtOrDefault(column))).ToList();
        var room = page.Width - lines[0].Look.Edge - gap * (columns.Count - 1) - 2 * page.TablePad - 1;
        var isWrapped = columns.Sum() > room;
        columns = isWrapped ? Squeeze(columns, room) : Spread(columns, room);
        foreach (var line in lines)
        {
            var left = page.TablePad;
            var cells = new List<Cell>();
            foreach (var (cell, width) in line.Look.Cells.All.ToArray().Zip(columns))
            {
                cells.Add(cell with { Left = left, Width = width });
                left += width + gap;
            }
            var row = sheet.Rows[line.At];
            var words = text.Substring(row.Start, row.Length);
            var isHere = Holds(row, caret.Start, text) || Holds(row, caret.End, text);
            put(line.At, isWrapped ? isHere ? Expose(line, cells, words) : Wrap(line, cells, words) : Push(line, cells, words));
        }
    }

    /// <summary>光标在不在这一行。篇末没有换行的那一行，停在最后也算。</summary>
    private static bool Holds(Sheet.Row row, int place, string text) => place >= row.Start && (place < row.End || place == text.Length && place == row.End && text[^1] != '\n');

    /// <summary>格子前面收着的那个字露出来，照正好的宽度撑到这一格该开始的地方。</summary>
    private LineLook Push(Line line, List<Cell> cells, string words)
    {
        var own = Plain(line.Look, cells);
        var mixer = new Mixer(words.Length);
        foreach (var run in own.Runs) mixer.Add(run.Range, _ => run.Look);
        var end = 0.0;
        foreach (var (cell, width) in cells.Zip(line.Widths))
        {
            var slack = Math.Max(0, cell.Width - width);
            var start = cell.Left + cell.Align switch { CellAlign.Center => slack / 2, CellAlign.End => slack, _ => 0 };
            var sign = cell.Range.Start - 1;
            if (sign >= 0 && start > end)
            {
                // 竖线涂成底下的颜色，空格本来就看不见。
                var look = own.Text with { Ink = page[line.Look.Kind is PaintKind.TableHead && page.Skin.Slot.Table == "fill" ? Use.Sunk : Use.Page], Weight = 400, Spacing = 0 };
                var pushed = look with { Spacing = start - end - ruler.Width(words.Substring(sign, 1), [new Dressed(new Span(0, 1), look)]) };
                mixer.Add(new Span(sign, sign + 1), _ => pushed);
                end = start;
            }
            end += width;
        }
        return own with { Runs = mixer.Mix(own.Text) };
    }

    /// <summary>重新对齐的时候，上次推出来的不能还留着。</summary>
    private static LineLook Plain(LineLook look, List<Cell> cells)
    {
        var runs = new List<Dressed>();
        var last = 0;
        foreach (var cell in cells)
        {
            if (cell.Range.Start > last) runs.Add(new Dressed(new Span(last, cell.Range.Start), look.Text with { IsHidden = true }));
            runs.AddRange(cell.Runs.Where(it => it.Look != look.Text).Select(it => it with { Range = it.Range.Shifted(cell.Range.Start) }));
            last = cell.Range.End;
        }
        // 末一格后面的竖线也收着。长度由外面夹住。
        runs.Add(new Dressed(new Span(last, int.MaxValue), look.Text with { IsHidden = true }));
        return look with { Cells = [.. cells], Runs = [.. runs], IsWrapped = false };
    }

    /// <summary>栏里放不下，每一格自己折行。原文收起来，字另外画。</summary>
    private LineLook Wrap(Line line, List<Cell> cells, string words)
    {
        var inner = page.CellLine;
        var hasMath = CellFlow.Needs(cells);
        var height = Math.Max(inner, cells.Max(it => hasMath ? CellFlow.Of(it, ruler, it.Width, inner).Height : ruler.Height(it.Words, it.Runs, it.Width, inner))) + Math.Round(page.Size * 0.7);
        var tail = words.EndsWith('\n') ? words.Length - 1 : words.Length;
        return line.Look with
        {
            Cells = [.. cells], IsWrapped = true, IsFolded = true, Above = height, Height = 1, Baseline = 1, Indent = line.Look.Edge, Washes = default, Dots = default, Leads = default, Maths = default,
            Runs = [new Dressed(new Span(0, tail), line.Look.Text with { IsHidden = true })],
        };
    }

    /// <summary>光标在这一行：露出原文。</summary>
    private LineLook Expose(Line line, List<Cell> cells, string words)
    {
        var text = new TextLook(page.Font(Voice.Mono), page.CodeSize, 400, page[Use.Syn]);
        var height = Math.Round(page.CodeSize * 1.7);
        return line.Look with
        {
            Cells = [.. cells], IsWrapped = true, IsFolded = false, Above = 6, Height = height, Baseline = Math.Round(height / 2 + PageStyle.Middle(page.CodeSize)),
            Text = line.Look.Text, Washes = default, Dots = default, Leads = default, Maths = default, Indent = line.Look.Edge,
            Runs = Raw(cells, words.Length, text),
        };
    }

    private Values<Dressed> Raw(List<Cell> cells, int length, TextLook text)
    {
        var mixer = new Mixer(length);
        mixer.Add(new Span(0, length), _ => text);
        foreach (var cell in cells) mixer.Add(cell.Range, look => look with { Ink = page[Use.Ink] });
        return mixer.Mix(default);
    }

    /// <summary>地方有多的，匀给每一栏，表格和正文一样宽。</summary>
    private static List<double> Spread(List<double> columns, double room)
    {
        var extra = (room - columns.Sum()) / columns.Count;
        return [.. columns.Select(it => it + extra)];
    }

    /// <summary>窄的几栏不动，宽的几栏平分剩下的。</summary>
    private List<double> Squeeze(List<double> columns, double room)
    {
        var (settled, rest) = (new HashSet<int>(), room);
        while (settled.Count < columns.Count)
        {
            var share = rest / (columns.Count - settled.Count);
            var narrow = Enumerable.Range(0, columns.Count).FirstOrDefault(it => !settled.Contains(it) && columns[it] <= share, -1);
            if (narrow < 0) break;
            settled.Add(narrow);
            rest -= columns[narrow];
        }
        var each = Math.Max(page.Size * 2, rest / Math.Max(1, columns.Count - settled.Count));
        return [.. columns.Select((width, at) => settled.Contains(at) ? width : each)];
    }
}
