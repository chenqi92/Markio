using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>一行开头的记号能不能开始新的一块。</summary>
internal sealed partial class BlockParser
{
    /// <summary>从 <c>line.Head</c> 起认一次。认出来了可能还能接着认：<c>&gt; - # 标题</c>。</summary>
    private bool StartBlock(bool isLazy)
    {
        if (line.IsBlank) return false;
        if (line.Indent >= 4)
        {
            // 段落的下一行缩进再多也还是那一段。
            if (isLazy) return false;
            line.SkipColumns(4);
            Push(NodeKind.Code, line.Offset);
            return true;
        }
        var inParagraph = Container == NodeKind.Paragraph;
        var isStarted = line.HeadUnit switch
        {
            '>' => StartQuote(),
            '#' => StartHeading(),
            '`' or '~' => StartFence(),
            '$' => StartMath(),
            '<' => StartHtml(inParagraph),
            '%' => StartComment(),
            '^' => !inParagraph && StartBlockId(),
            '[' => StartFootnote(),
            '=' => inParagraph && Underline(),
            '-' => inParagraph && Underline() || StartRule() || StartItem(),
            '*' => StartRule() || StartItem(),
            '_' => StartRule(),
            '+' or >= '0' and <= '9' => StartItem(),
            _ => false,
        };
        return isStarted || StartTable();
    }

    private bool StartHtml(bool inParagraph)
    {
        if (HtmlScan.BlockStart(text, line.Head, line.End, inParagraph) is not (> 0 and var type)) return false;
        Push(NodeKind.Html, line.Head, mark: (char)type);
        return true;
    }

    private bool StartQuote()
    {
        var start = line.Head;
        if (Callout.Header(text, start, line.End) is not { } header)
        {
            line.SkipQuoteMark();
            Push(NodeKind.Quote, start);
            return true;
        }
        Push(NodeKind.Callout, start);
        if (isOver) return true;
        sketch.Nodes.Last.From = sketch.Chunk.Names.Count;
        sketch.Chunk.Names.Add(header.Kind);
        var title = text.Trim(header.Title, line.End);
        if (title.Length > 0)
        {
            AddLeaf(NodeKind.CalloutTitle, title.Start, title);
            // 只有标题的，下一行不写 `>` 也还能接着写。
            opens.Last.ChildEnd = null;
        }
        line.SkipTo(line.End);
        return true;
    }

    private bool StartHeading()
    {
        var (start, level) = (line.Head, text.Run('#', line.Head));
        if (level > 6 || start + level < line.End && !IsBlank(text[start + level])) return false;
        var title = text.Trim(start + level, line.End);
        // 结尾的一串 `#` 是装饰，前面要隔着空格。
        var sign = title.End;
        while (sign > title.Start && text[sign - 1] == '#') sign--;
        if (sign < title.End && (sign == title.Start || IsBlank(text[sign - 1]))) title = text.Trim(title.Start, sign);
        AddLeaf(NodeKind.Heading, start, title, (byte)level);
        return true;
    }

    /// <summary>段落下面的一行 <c>===</c> 或 <c>---</c>，上面那一段变成标题。</summary>
    private bool Underline()
    {
        var mark = line.HeadUnit;
        if (!line.IsBlankFrom(line.Head + text.Run(mark, line.Head))) return false;
        var at = opens[depth - 1].Node;
        // 上面全是链接的定义，那这一行只是文字。
        if (!SettleDefinitions(at, out _)) return true;
        ref var node = ref sketch.Nodes[at];
        (node.Kind, node.Detail, node.End) = (NodeKind.Heading, (byte)(mark == '=' ? 1 : 2), line.End);
        opens.Pop();
        depth--;
        Seal(at);
        line.SkipTo(line.End);
        return true;
    }

    private bool StartRule()
    {
        if (noRuleBefore > line.Head) return false;
        var (mark, at, count) = (line.HeadUnit, line.Head, 0);
        for (; at < line.End && (text[at] == mark || IsBlank(text[at])); at++)
        {
            if (text[at] == mark) count++;
        }
        if (at < line.End || count < 3)
        {
            noRuleBefore = at;
            return false;
        }
        AddLeaf(NodeKind.Rule, line.Head, default);
        return true;
    }

    private bool StartFence()
    {
        var (start, width, mark) = (line.Head, line.Indent, line.HeadUnit);
        var length = text.Run(mark, start);
        if (length < 3 || mark == '`' && text.Find(mark, start + length, line.End) >= 0) return false;
        Push(NodeKind.Code, start, width, mark, length);
        if (isOver) return true;
        sketch.Fences.Add(new Sketch.Fence(sketch.Nodes.Count - 1, mark, length, text.Trim(start + length, line.End)));
        line.SkipTo(line.End);
        return true;
    }

    private bool StartMath()
    {
        if (!line.IsMathFence || !MathCloses()) return false;
        Push(NodeKind.Math, line.Head, line.Indent);
        if (!isOver) line.SkipTo(line.End);
        return true;
    }

    /// <summary>没有结尾的 <c>$$</c> 会把后面整篇都吞进公式，正在输入时尤其明显，所以先看看有没有结尾。</summary>
    private bool MathCloses()
    {
        // 段落、表格、列表会为它让开，要在它们外面找。
        var outer = depth;
        while (outer > 0 && !opens[outer - 1].Kind.HoldsBlocks()) outer--;
        var owner = outer == 0 ? -1 : opens[outer - 1].Node;
        if (unclosedMath is { } known && known.Node == owner && line.Start < known.End)
        {
            sketch.Chunk.HasOpenMath |= owner == -1;
            return false;
        }
        var here = line;
        var isClosed = FindMathEnd(outer, owner);
        line = here;
        return isClosed;
    }

    private bool FindMathEnd(int outer, int owner)
    {
        while (line.Next < text.Count)
        {
            if (outer == 0)
            {
                // 外面没有别的，直接找下一个记号，不用一行行地认。
                var start = text.Find('$', line.Next, text.Count);
                if (start < 0) break;
                while (start > line.Next && !IsNewline(text[start - 1])) start--;
                line.Next = start;
            }
            line.Read();
            if (Match(outer, looksAhead: true) != outer)
            {
                unclosedMath = (owner, line.Start);
                return false;
            }
            if (line.IsMathFence) return true;
        }
        unclosedMath = (owner, int.MaxValue);
        sketch.Chunk.HasOpenMath |= outer == 0;
        return false;
    }

    internal static bool IsBlockIdChar(char c) =>
        c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-';

    internal static int FindPercentClose(Units units, int from, int to)
    {
        for (var i = from; i + 1 < to; i++)
        {
            if (units[i] == '\\')
            {
                i++;
                continue;
            }
            if (units[i] == '%' && units[i + 1] == '%') return i;
        }
        return -1;
    }

    private bool StartComment()
    {
        if (text[line.Head + 1] != '%') return false;
        var close = FindPercentClose(text, line.Head + 2, line.End);
        if (close >= 0)
        {
            if (text.SkipBlanks(close + 2, line.End) != line.End) return false;
            AddLeaf(NodeKind.Comment, line.Head, default);
            return true;
        }
        Push(NodeKind.Comment, line.Head);
        if (!isOver) line.SkipTo(line.End);
        return true;
    }

    private bool StartBlockId()
    {
        var from = line.Head + 1;
        var to = from;
        while (to < line.End && IsBlockIdChar(text[to])) to++;
        if (to == from || text.SkipBlanks(to, line.End) != line.End) return false;
        var name = text.Text(from, to);
        AddLeaf(NodeKind.BlockId, line.Head, default);
        if (!isOver)
        {
            sketch.Nodes.Last.From = sketch.Chunk.Names.Count;
            sketch.Chunk.Names.Add(name);
        }
        return true;
    }

    private bool StartFootnote()
    {
        var start = line.Head;
        if (text[start + 1] != '^' || depth >= Deepest) return false;
        var at = start + 2;
        while (at < line.End && text[at] != ']' && !IsBlank(text[at])) at++;
        if (at == start + 2 || at >= line.End || text[at] != ']' || text[at + 1] != ':') return false;
        line.SkipTo(at + 2);
        line.SkipTo(line.Head);
        Push(NodeKind.Footnote, start);
        if (isOver) return true;
        var name = text.Text(start + 2, at);
        sketch.Nodes.Last.From = sketch.Chunk.Names.Count;
        sketch.Chunk.Names.Add(name);
        sketch.Chunk.Notes.Add(name);
        return true;
    }

    private bool StartItem()
    {
        if (depth >= Deepest || ItemMark() is not var (length, mark)) return false;
        var (start, margin) = (line.Head, line.Indent);
        line.SkipTo(start + length);
        // 记号后面空一到四格都算记号的，再多就是缩进的代码，只算一格。
        var after = line;
        while (line.Column - after.Column <= 5 && line.Offset < line.End && IsBlank(text[line.Offset])) line.SkipBlank();
        var gap = line.Column - after.Column;
        if (gap is < 1 or > 4 || line.Offset >= line.End)
        {
            line = after;
            if (gap > 0) line.SkipBlank();
            gap = 1;
        }
        if (Container != NodeKind.List || opens[depth - 1].Mark != mark) Push(NodeKind.List, start, mark: mark);
        if (!isOver) Push(NodeKind.Item, start, margin + length + gap);
        return true;
    }

    /// <summary>列表记号有多长，是哪一种。</summary>
    private (int Length, char Mark)? ItemMark()
    {
        var (start, at) = (line.Head, line.Head);
        while (at < line.End && at - start < 9 && IsDigit(text[at])) at++;
        var digits = at - start;
        var mark = at < line.End ? text[at] : '\0';
        if (digits > 0 && mark is not ('.' or ')')) return null;
        at++;
        if (at < line.End && !IsBlank(text[at])) return null;
        // 空着的一项、不从 1 开始的，不能打断一段。
        if (Container == NodeKind.Paragraph && (line.IsBlankFrom(at) || digits > 0 && Number(text.Slice(start, start + digits), 10) != 1)) return null;
        return (at - start, mark);
    }

    private bool StartTable()
    {
        if (Container == NodeKind.Table)
        {
            AddRow(line.Head, line.End, isHead: false);
            line.SkipTo(line.End);
            return true;
        }
        if (Container != NodeKind.Paragraph || opens[depth - 1].IsTried || Table.Aligns(text, line.Head, line.End) is not { } found) return false;
        var at = opens[depth - 1].Node;
        var (first, head) = (sketch.Nodes[at].From, sketch.Segments.Last);
        if (Table.Cells(text, head.From, head.To).Count != found.Count)
        {
            opens[depth - 1].IsTried = true;
            return false;
        }
        // 表头是段落的最后一行，再上面的还是一段。
        sketch.Segments.Pop();
        if (sketch.Segments.Count > first)
        {
            sketch.Nodes[at].End = sketch.Segments.Last.To;
            Seal(at);
        }
        else sketch.Nodes.Pop();
        opens.Pop();
        Append(NodeKind.Table, head.From, line.End);
        opens.Add(new Open(sketch.Nodes.Count - 1, NodeKind.Table, line.Start));
        aligns = found;
        AddRow(head.From, head.To, isHead: true);
        line.SkipTo(line.End);
        return true;
    }

    private void AddRow(int from, int to, bool isHead)
    {
        var row = sketch.Nodes.Count;
        Append(isHead ? NodeKind.HeadRow : NodeKind.Row, from, to);
        var cells = Table.Cells(text, from, to);
        for (var index = 0; index < cells.Count; index++)
        {
            Append(NodeKind.Cell, cells[index].Start, cells[index].End, (byte)(index < aligns.Count ? aligns[index] : CellAlign.Start));
            AddCellText(cells[index]);
            Seal(sketch.Nodes.Count - 1);
        }
        // 少写的几格补成空的。
        var end = cells.Count > 0 ? cells[^1].End : to;
        for (var index = cells.Count; index < aligns.Count && sketch.Nodes.Count < 200_000; index++)
        {
            Append(NodeKind.Cell, end, end, (byte)aligns[index]);
            Seal(sketch.Nodes.Count - 1);
        }
        Seal(row);
        sketch.Nodes[opens.Last.Node].End = line.End;
    }

    /// <summary>格子里的 <c>\|</c> 是一条普通的竖线，写在代码里也一样。</summary>
    private void AddCellText(Span cell)
    {
        var from = text.SkipBlanks(cell.Start, cell.End);
        for (var at = from; at < cell.End; at++)
        {
            if (text[at] != '\\') continue;
            if (at + 1 < cell.End && text[at + 1] == '|')
            {
                sketch.Segments.Add(new Segment(from, at, EndsLine: false));
                from = at + 1;
            }
            at++;
        }
        sketch.Segments.Add(new Segment(from, cell.End, EndsLine: false));
    }
}
