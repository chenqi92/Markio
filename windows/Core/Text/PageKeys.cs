using System.Globalization;
using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>回车、退格、Tab。</summary>
internal sealed partial class Page
{
    /// <summary>代码里缩进一次几格。</summary>
    private const int CodeStep = 4;

    private Typed? Enter(Span select)
    {
        var at = LineAt(select.Start);
        var line = this[at];
        // 光标在记号前面，或者选了几行，都照平常的来。
        if (select.Start < line.Inner || select.End > line.Tail) return null;
        if (line.IsTable) return NextRow(at);
        var margin = Margin(line, line.Inner);
        if (line.IsVerbatim)
        {
            var indent = text.Text(line.Inner, Math.Min(text.SkipBlanks(line.Inner, line.Tail), select.Start));
            return Typed.Put(Newline + margin + indent, select);
        }
        if (IsEmpty(line)) return Leave(at, select);
        if (line.Bullet is { } bullet)
        {
            var typed = Typed.Put(Newline + text.Text(line.Start, bullet.Range.Start) + NextSign(bullet), select);
            if (bullet.Kind is BulletKind.Number) typed.Edits.AddRange(Renumbered(at));
            return typed;
        }
        // 另起一段要空一行。还在引用、列表里，新的一段也留在里面。
        return Typed.Put(Newline + (line.Quote > 0 ? margin.TrimEnd() : "") + Newline + margin, select);
    }

    /// <summary>下一项的记号。勾过的任务，下一项是没勾的。</summary>
    private string NextSign(PaintBullet bullet)
    {
        var sign = text.Text(bullet.Range);
        if (bullet.Kind is BulletKind.Dot) return sign;
        if (bullet.Kind is BulletKind.Task) return BeforeBox(sign) + "[ ] ";
        var digits = text.Text(NumberOf(bullet));
        return Written(ValueOf(digits) + 1) + sign[digits.Length..];
    }

    private static string BeforeBox(string sign) => sign.IndexOf('[') is >= 0 and var box ? sign[..box] : sign;

    private static string Written(int number) => number.ToString(CultureInfo.InvariantCulture);

    private static int ValueOf(string digits) => int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>编号的那几个数字，最多九个。</summary>
    private Span NumberOf(PaintBullet bullet)
    {
        var end = bullet.Range.Start;
        while (end < bullet.Range.End && IsDigit(text[end])) end++;
        return bullet.Range with { End = end };
    }

    /// <summary>中间多了一项，后面原来接着数的跟着加一。</summary>
    private List<TextEdit> Renumbered(int after)
    {
        var (first, edits) = (this[after], new List<TextEdit>());
        var last = ValueOf(text.Text(NumberOf(first.Bullet!)));
        for (var next = ItemEnd(after); next < Count; next = ItemEnd(next))
        {
            var line = this[next];
            if (line.Quote != first.Quote || line.Level != first.Level || line.Bullet is not { Kind: BulletKind.Number } bullet) break;
            var range = NumberOf(bullet);
            if (ValueOf(text.Text(range)) != ++last) break;
            edits.Add(new TextEdit(range, Written(last + 1)));
        }
        return edits;
    }

    /// <summary>空着的一项、空着的一行引用里又按了回车：退出一层。</summary>
    private Typed? Leave(int at, Span select)
    {
        var line = this[at];
        if (line.Row.Bullet is not null) return Outdent(at, select) ?? DropSign(at, select);
        return line.Quote > 0 ? DropQuote(at, select) : null;
    }

    private Typed? Backspace(Span select)
    {
        if (!select.IsEmpty) return null;
        var (caret, at) = (select.Start, LineAt(select.Start));
        var line = this[at];
        if (line.IsTable)
        {
            // 格子的开头再往前就是竖线，删了整张表会散。
            var cells = line.Cells;
            var cell = Array.FindIndex(cells, it => it.Start == caret);
            return cell < 0 ? null : Typed.Go(Span.At(cell > 0 ? cells[cell - 1].End : caret));
        }
        if (caret == line.Inner && line.Row.Bullet is not null) return Outdent(at, select) ?? DropSign(at, select);
        if (line.IsHeading && caret > line.Inner && text.Run('#', line.Inner) >= text.Trim(line.Inner, caret).End - line.Inner)
        {
            return Typed.Keeping([new TextEdit(new Span(line.Inner, caret), "")], select);
        }
        if (caret == line.Inner && line.Quote > 0 && line.Level == 0) return DropQuote(at, select);
        // 上面隔着一个空行就是另一段，一次并过去。
        if (caret != line.Start || at < 2 || !this[at - 1].IsGap || line.IsVerbatim) return null;
        var above = this[at - 2];
        var isText = above.Kind is PaintKind.Heading or PaintKind.Body or PaintKind.Blank;
        if (!line.IsBlank && !isText || above.IsVerbatim || above.IsTable) return null;
        return Typed.Keeping([new TextEdit(new Span(above.Tail, caret), "")], select);
    }

    /// <summary>列表里换一层，表格里换一格，代码里缩进。别处什么也不做：正文行首的空格会把一段变成代码。</summary>
    private Typed Tab(Span select, bool isDeeper)
    {
        var at = LineAt(select.Start);
        var line = this[at];
        if (line.IsTable) return NextCell(at, select.Start, isDeeper) ?? Typed.Go(select);
        if (line.IsVerbatim) return ShiftCode(select, isDeeper);
        var item = ItemOf(at);
        var moved = item < 0 ? null : isDeeper ? Indent(item, select) : Outdent(item, select);
        return moved ?? Typed.Go(select);
    }

    /// <summary>代码里没选字就在光标处空出四格，选了就整行整行地挪。</summary>
    private Typed ShiftCode(Span select, bool isDeeper)
    {
        var step = new string(' ', CodeStep);
        if (isDeeper && select.IsEmpty) return Typed.Put(step, select);
        var (edits, last) = (new List<TextEdit>(), LineAt(select.End));
        for (var at = LineAt(select.Start); at <= last; at++)
        {
            var line = this[at];
            if (!line.IsVerbatim) continue;
            var inner = line.Inner;
            if (isDeeper)
            {
                if (!IsEmpty(line)) edits.Add(new TextEdit(Span.At(inner), step));
                continue;
            }
            var width = inner < line.Tail && text[inner] == '\t' ? 1 : Math.Min(Math.Min(text.Run(' ', inner), CodeStep), line.Tail - inner);
            if (width > 0) edits.Add(new TextEdit(new Span(inner, inner + width), ""));
        }
        return Typed.Keeping(edits, select);
    }

    /// <summary>整项连同下面的往里一层，成为上一项的下级。</summary>
    private Typed? Indent(int item, Span select)
    {
        var before = ItemBefore(item);
        if (before < 0 || this[before].Bullet is not { } bullet || this[item].Bullet is not { } own) return null;
        // 上一项的正文从哪里开始，这一项的记号就放到哪里。任务的方框不算。
        var width = new string(' ', BeforeBox(text.Text(bullet.Range)).Length);
        var margin = own.Range.Start - this[item].Start;
        var (edits, end) = (new List<TextEdit>(), ItemEnd(item));
        for (var at = item; at < end; at++)
        {
            var line = this[at];
            // 后几行放在外层的记号和缩进后面。
            if (!line.IsBlank) edits.Add(new TextEdit(Span.At(at == item ? own.Range.Start : Math.Min(line.Start + margin, line.Inner)), width));
        }
        return Typed.Keeping(edits, select);
    }

    /// <summary>往外一层。已经在最外面就是空的。</summary>
    private Typed? Outdent(int item, Span select)
    {
        var first = this[item];
        if (first.Bullet is not { } bullet) return null;
        // 上一层的记号在第几个字，就退到那里。
        var (own, outer) = (bullet.Range.Start - first.Start, int.MaxValue);
        for (var at = item - 1; at >= 0 && this[at].Quote >= first.Quote; at--)
        {
            var above = this[at];
            if (above.Level >= first.Level || above.Bullet is not { } sign) continue;
            outer = sign.Range.Start - above.Start;
            break;
        }
        if (own <= outer) return null;
        var (edits, end) = (new List<TextEdit>(), ItemEnd(item));
        for (var at = item; at < end; at++)
        {
            var line = this[at];
            if (line.IsBlank) continue;
            var start = line.Start + outer;
            var gone = text.SkipBlanks(start, Math.Min(line.Start + own, line.Tail));
            if (gone > start) edits.Add(new TextEdit(new Span(start, gone), ""));
        }
        return Typed.Keeping(edits, select);
    }

    /// <summary>去掉记号，变成普通的一段。上面还有别的项时要空一行，不然会算作上一项的后半段。</summary>
    private Typed? DropSign(int at, Span select)
    {
        var line = this[at];
        if (line.Bullet is not { } bullet) return null;
        var follows = at > 0 && this[at - 1].Level > 0 && !this[at - 1].IsBlank;
        return Drop(line.Start, bullet.Range.End, text.Text(line.Start, bullet.Range.Start), follows, select);
    }

    /// <summary>去掉最里面一层引用。</summary>
    private Typed? DropQuote(int at, Span select)
    {
        var line = this[at];
        var head = text.Text(line.Start, line.Inner);
        var sign = head.LastIndexOf('>');
        if (sign < 0) return null;
        var follows = at > 0 && this[at - 1].Quote >= line.Quote && !this[at - 1].IsBlank;
        return Drop(line.Start, line.Inner, head[..sign], follows, select);
    }

    private Typed Drop(int start, int end, string margin, bool follows, Span select) =>
        Typed.Keeping([new TextEdit(new Span(start, end), follows ? margin.TrimEnd() + Newline + margin : margin)], select);

    /// <summary>下面加一行空的，光标在第一格。最后一行本来就空着，再按就是写完了，离开表格。</summary>
    private Typed? NextRow(int at)
    {
        var line = this[at];
        var margin = Margin(line, line.Inner);
        var isLast = at + 1 >= Count || this[at + 1].Kind is not PaintKind.Table;
        if (line.Kind is PaintKind.Table && isLast && Array.TrueForAll(line.Cells, cell => cell.IsEmpty))
        {
            return Typed.Put(margin.TrimEnd() + Newline + margin, new Span(line.Start, line.Tail));
        }
        var head = at;
        while (head >= 0 && this[head].Kind is not PaintKind.TableHead) head--;
        if (head < 0) return null;
        // 表头下面是分隔线，新的一行放在它后面。
        var (end, start) = (this[at == head ? head + 1 : at].Tail, Newline + margin);
        var row = string.Concat(Enumerable.Repeat("  |", this[head].Row.Cells.Count));
        return new Typed([new TextEdit(Span.At(end), $"{start}|{row}")], Span.At(end + start.Length + 2));
    }

    /// <summary>前后一格，整格选中。最后一格再往后就加一行。</summary>
    private Typed? NextCell(int at, int caret, bool isForward)
    {
        var own = this[at].Cells;
        var here = Array.FindLastIndex(own, cell => cell.Start <= caret);
        var next = isForward ? here + 1 : Math.Max(here, 0) - 1;
        if (next >= 0 && next < own.Length) return Typed.Go(own[next]);
        // 表头和第一行中间隔着一条分隔线。
        for (var step = 1; step <= 2; step++)
        {
            var row = isForward ? at + step : at - step;
            if (row < 0 || row >= Count) break;
            if (this[row].Kind is not (PaintKind.Table or PaintKind.TableHead)) continue;
            if (this[row].Cells is [var first, .. var rest]) return Typed.Go(isForward || rest.Length == 0 ? first : rest[^1]);
            break;
        }
        return isForward ? NextRow(at) : null;
    }
}
