using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>段落、引用、列表、表格、代码块的样子。</summary>
internal sealed partial class LookBuilder
{
    private void AddParagraph(int at, int start, int end)
    {
        if (chunk.IsFormula(at))
        {
            Fill(start, end, PaintKind.Math.It);
            return;
        }
        // 整段只有一张图的，画成大图。
        if (chunk.Nodes[at].Stop <= at + 1) return;
        var child = chunk.Nodes[at + 1];
        if (child.Kind != NodeKind.Link || child.Stop != chunk.Nodes[at].Stop || child.Start != start || child.End != text.Trim(start, end).End) return;
        var link = chunk.Links[child.From];
        if (link.Picture is not { } target) return;
        var label = link.Kind == LinkKind.Embed ? link.Label ?? "" : new PlainText(chunk, text).Of(at + 1);
        Fill(start, end, new PaintKind.Picture(target, label));
        Hide(start, end, start, end);
    }

    private void AddQuote(int start, int end)
    {
        foreach (ref var row in Rows(start, end))
        {
            row.Quote++;
            var sign = text.SkipBlanks(row.Inner, row.End);
            // 段落的后几行可以省掉 `>`。
            if (sign >= row.End || text[sign] != '>') continue;
            var after = sign + 1 < row.End && IsBlank(text[sign + 1]) ? sign + 2 : sign + 1;
            // 左边画了竖线，记号不用再露出来。
            Bury(ref row, row.Inner, after);
            row.Inner = after;
            if (text.IsWhite(after, row.End)) row.Kind = PaintKind.Blank.It;
        }
    }

    /// <summary>第一行的 <c>[!tip]-</c> 收起来，由界面写上这是什么。</summary>
    private void AddCallout(string kind, int start)
    {
        ref var row = ref rows[RowAt(start)];
        row.Kind = new PaintKind.Callout(kind);
        var title = text.Find(']', row.Inner, row.End) + 1;
        if (title == 0) return;
        while (title < row.End && text[title] is '+' or '-') title++;
        Hide(row.Inner, text.SkipBlanks(title, row.End), row.Start, row.End);
    }

    private void AddItem(in Node node)
    {
        var start = node.Start;
        var lines = Rows(start, node.End);
        ref var row = ref lines[0];
        var (inner, stop, sign) = (row.Inner, row.End, start);
        while (sign < stop && IsDigit(text[sign])) sign++;
        BulletKind kind = sign > start ? BulletKind.Number.It : BulletKind.Dot.It;
        var content = text.SkipBlanks(Math.Min(sign + 1, stop), stop);
        var after = content;
        if (node.Kind == NodeKind.Task)
        {
            kind = new BulletKind.Task(node.Detail == 1, node.From - row.Start);
            after = text.SkipBlanks(Math.Min(node.From + 2, stop), stop);
        }
        row.Bullet = new PaintBullet(kind, new Span(start - row.Start, after - row.Start));
        row.Inner = after;
        // 缩进由界面按层级画，原文里那几个空格一直收着。
        Bury(ref row, Math.Min(inner, start), start);
        var own = Math.Max(0, start - inner) + content - start;
        foreach (ref var next in lines[1..])
        {
            var to = Math.Min(next.Inner + own, text.SkipBlanks(next.Inner, next.End));
            Bury(ref next, next.Inner, to);
            next.Inner = to;
        }
    }

    private void AddTable(int at, int start, int end)
    {
        Fill(start, end, PaintKind.Table.It);
        for (var line = at + 1; line < chunk.Nodes[at].Stop; line = chunk.Nodes[line].Stop)
        {
            var index = RowAt(chunk.Nodes[line].Start);
            ref var row = ref rows[index];
            if (chunk.Nodes[line].Kind == NodeKind.HeadRow)
            {
                row.Kind = PaintKind.TableHead.It;
                if (index + 1 < rows.Count)
                {
                    ref var rule = ref rows[index + 1];
                    rule.Kind = PaintKind.TableRule.It;
                    Hide(rule.Inner, rule.End, rule.Inner, rule.End);
                }
            }
            var from = row.Inner;
            for (var cell = line + 1; cell < chunk.Nodes[line].Stop; cell = chunk.Nodes[cell].Stop)
            {
                var node = chunk.Nodes[cell];
                var range = text.Trim(Within(node.Start, from, row.End), Within(node.End, from, row.End));
                Bury(ref row, from, range.Start);
                from = range.End;
                HideSlashes(range);
                row.Cells.Add(new PaintCell(range.Shifted(-row.Start), (CellAlign)node.Detail));
            }
            Bury(ref row, from, row.End);
            row.Cells.Trim();
        }
    }

    /// <summary>不出 <paramref name="low"/> 到 <paramref name="high"/>。空着的一格可能写在这一行外面，两头反过来时听后一个的。</summary>
    private static int Within(int place, int low, int high) => Math.Min(Math.Max(place, low), high);

    /// <summary>格子里的竖线一定要转义，写在代码里也一样。</summary>
    private void HideSlashes(Span cell)
    {
        for (var at = cell.Start; at < cell.End; at++)
        {
            if (text[at] != '\\') continue;
            if (text[at + 1] == '|') Hide(at, at + 1, at, at + 2);
            at++;
        }
    }

    /// <summary>有围栏的代码块、公式块，头尾两行收起来。</summary>
    private void AddFenced(int start, int end, PaintKind kind)
    {
        Fill(start, end, kind);
        var lines = Rows(start, end);
        var (mark, length) = (text[start], text.Run(text[start], start));
        // 脚注的名字和围栏可能写在同一行，名字要留着。
        var inner = lines[0].Inner;
        AddFence(ref lines[0], start, end, text.SkipBlanks(inner, start) == start ? inner : start);
        ref var last = ref lines[^1];
        var sign = text.SkipBlanks(last.Inner, last.End);
        var count = text.Run(mark, sign);
        if (lines.Length > 1 && count >= length && text.SkipBlanks(sign + count, last.End) == last.End) AddFence(ref last, start, end, last.Inner);
    }

    private void AddFence(ref Look.Row row, int start, int end, int from)
    {
        row.Kind = PaintKind.Fence.It;
        Hide(from, row.End, start, end);
    }
}
