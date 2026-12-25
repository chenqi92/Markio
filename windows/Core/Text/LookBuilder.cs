using Markio.Formulas;
using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>照语法树算出每一行的样子。</summary>
/// <param name="text">这一块自己的原文。</param>
internal sealed partial class LookBuilder(Chunk chunk, Units text)
{
    private Pile<Look.Row> rows;

    /// <summary>到这个下标为止都在链接的文字里，那里的井号不算标签。</summary>
    private int linkStop;
    private int near;

    /// <summary>到这个下标为止都已经画成公式了。</summary>
    private int drawnStop;

    public Look Build()
    {
        Split();
        if (chunk.Front is { } front) Fill(front.Range.Start, front.Range.End, PaintKind.Front.It);
        for (var at = 0; at < chunk.Nodes.Count; at++) Add(at);
        foreach (ref var row in rows.All)
        {
            row.Marks.Sort((one, other) => one.Start != other.Start ? one.Start - other.Start : one.End - other.End);
            row.Runs.Trim();
            row.Marks.Trim();
        }
        rows.Trim();
        return new Look(rows.Raw);
    }

    /// <summary>行的切法要和解析器一样：<c>\n</c>、<c>\r\n</c>、单独的 <c>\r</c> 都算换行。</summary>
    private void Split()
    {
        var start = 0;
        do
        {
            var end = text.LineEnd(start);
            var next = text.AfterNewline(end);
            PaintKind kind = text.IsWhite(start, end) ? PaintKind.Blank.It : PaintKind.Body.It;
            rows.Add(new Look.Row { Start = start, End = end, Inner = start, Length = next - start, Kind = kind });
            start = next;
        }
        while (start < text.Count);
    }

    private void Add(int at)
    {
        ref var node = ref chunk.Nodes[at];
        var (start, end) = (node.Start, node.End);
        switch (node.Kind)
        {
            case NodeKind.Paragraph: AddParagraph(at, start, end); break;
            case NodeKind.Heading:
                Fill(start, end, new PaintKind.Heading(node.Detail));
                Wrap(at, start, end);
                break;
            case NodeKind.Quote: AddQuote(start, end); break;
            case NodeKind.Callout:
                AddQuote(start, end);
                AddCallout(chunk.Names[node.From], start);
                break;
            case NodeKind.List:
                foreach (ref var row in Rows(start, end)) row.Level++;
                break;
            case NodeKind.Item or NodeKind.Task: AddItem(node); break;
            case NodeKind.Table: AddTable(at, start, end); break;
            case NodeKind.Code:
                AddFenced(start, end, PaintKind.Code.It);
                AddInks(start, end);
                break;
            case NodeKind.Diagram when LanguageAt(start) == "mermaid": Draw(start, end, Said(node), isDiagram: true, isFenced: true); break;
            case NodeKind.Diagram: AddFenced(start, end, PaintKind.Code.It); break;
            case NodeKind.Indented: Fill(start, end, PaintKind.Code.It); break;
            case NodeKind.Math:
                if (Said(node) is var source && Formula.Of(source) is not null) Draw(start, end, source, isDiagram: false, isFenced: true);
                else AddFenced(start, end, PaintKind.Math.It);
                break;
            case NodeKind.Html: Fill(start, end, PaintKind.Html.It); break;
            case NodeKind.Credential or NodeKind.Rule:
                Fill(start, end, node.Kind == NodeKind.Rule ? PaintKind.Rule.It : PaintKind.Credential.It);
                Hide(start, end, start, end);
                break;
            case NodeKind.Comment:
                Fill(start, end, PaintKind.Html.It);
                Hide(start, end, start, end);
                break;
            case NodeKind.BlockId:
                Mark(start, end, RunKind.Footnote.It);
                Hide(start, end, start, end);
                break;
            case NodeKind.Footnote:
                ref var line = ref rows[RowAt(start)];
                line.Kind = PaintKind.Footnote.It;
                Mark(start, Math.Min(start + 4 + chunk.Names[node.From].Length, line.End), RunKind.Footnote.It);
                break;
            case NodeKind.Text when at >= linkStop:
                for (var place = start; Tags.Next(text, ref place, end) is { } tag;) Mark(tag.Start, tag.End, RunKind.Tag.It);
                break;
            // 转义用的反斜杠。
            case NodeKind.Escape: Hide(start, start + 1, start, start + 2); break;
            case NodeKind.CodeSpan: AddQuoted(start, end, '`', RunKind.Code.It); break;
            // 整段已经画成一张图了。
            case NodeKind.MathSpan or NodeKind.DisplaySpan when at < drawnStop: break;
            case NodeKind.MathSpan or NodeKind.DisplaySpan: AddFormula(node, start, end); break;
            case NodeKind.HtmlSpan: Mark(start, end, RunKind.Html.It); break;
            case NodeKind.CommentSpan:
                Mark(start, end, RunKind.Html.It);
                Hide(start, end, start, end);
                break;
            case NodeKind.BlockIdSpan:
                Mark(start, end, RunKind.Footnote.It);
                Hide(start, end, start, end);
                break;
            case NodeKind.Strong: AddInline(at, start, end, RunKind.Strong.It); break;
            case NodeKind.Emphasis: AddInline(at, start, end, RunKind.Emphasis.It); break;
            case NodeKind.Strike: AddInline(at, start, end, RunKind.Strike.It); break;
            case NodeKind.Highlight: AddInline(at, start, end, RunKind.Highlight.It); break;
            case NodeKind.Link:
                linkStop = Math.Max(linkStop, node.Stop);
                AddLink(at, start, end, chunk.Links[node.From]);
                break;
            case NodeKind.FootnoteMark: Mark(start, end, RunKind.Footnote.It); break;
        }
    }

    private void AddInline(int at, int start, int end, RunKind kind)
    {
        Mark(start, end, kind);
        Wrap(at, start, end);
    }

    /// <summary>子节点没有盖住的头和尾就是标记：<c>**</c>、<c># </c>、<c>](地址)</c>。</summary>
    private void Wrap(int at, int start, int end)
    {
        var stop = chunk.Nodes[at].Stop;
        if (stop <= at + 1) return;
        var last = at + 1;
        while (chunk.Nodes[last].Stop < stop) last = chunk.Nodes[last].Stop;
        Hide(start, chunk.Nodes[at + 1].Start, start, end);
        Hide(chunk.Nodes[last].End, end, start, end);
    }

    /// <summary>写在一行里、排得出来的公式整个收起来。</summary>
    private void AddFormula(in Node node, int start, int end)
    {
        var source = Said(node);
        if (Rows(start, end).Length > 1 || Formula.Of(source) is null)
        {
            AddQuoted(start, end, '$', RunKind.Math.It);
            return;
        }
        Mark(start, end, new RunKind.Formula(source));
        Hide(start, end, start, end);
    }

    /// <summary>行内代码和公式：两头一样多的记号。</summary>
    private void AddQuoted(int start, int end, char sign, RunKind kind)
    {
        Mark(start, end, kind);
        var width = text.Run(sign, start);
        if (width == 0 || end - start <= width * 2) return;
        Hide(start, start + width, start, end);
        Hide(end - width, end, start, end);
    }

    private void AddLink(int at, int start, int end, LinkNode link)
    {
        if (link.Picture is { } picture)
        {
            Mark(start, end, new RunKind.Image(picture));
            return;
        }
        var target = link.Target;
        Mark(start, end, target.IsExternal ? new RunKind.Link(target.Url, null, true) : new RunKind.Link(target.Path, target.Anchor, false));
        switch (link.Kind)
        {
            case LinkKind.Wiki or LinkKind.Embed:
                // 写了显示文字的，前面的目标也收起来。
                var open = start + (link.Kind == LinkKind.Embed ? 3 : 2);
                var bar = link.Label is null ? -1 : text.Find('|', open, end);
                Hide(start, bar < 0 ? open : bar + 1, start, end);
                Hide(end - 2, end, start, end);
                break;
            case LinkKind.Auto:
                if (text[start] != '<') break;
                Hide(start, start + 1, start, end);
                Hide(end - 1, end, start, end);
                break;
            default:
                Wrap(at, start, end);
                break;
        }
    }

    private void Fill(int start, int end, PaintKind kind)
    {
        foreach (ref var row in Rows(start, end)) row.Kind = kind;
    }

    private void Mark(int start, int end, RunKind kind)
    {
        if (start >= end) return;
        foreach (ref var row in Rows(start, end))
        {
            if (Cut(row, start, end) is { IsEmpty: false } range) row.Runs.Add(new PaintRun(range, kind));
        }
    }

    /// <summary>光标不在 <paramref name="from"/> 到 <paramref name="to"/> 里就收起来。</summary>
    private void Hide(int start, int end, int from, int to)
    {
        if (start >= end) return;
        foreach (ref var row in Rows(start, end))
        {
            if (Cut(row, start, end) is { IsEmpty: false } range) row.Marks.Add(new Look.Mark(range.Start, range.End, from, to));
        }
    }

    /// <summary>一直收着。</summary>
    private static void Bury(ref Look.Row row, int start, int end)
    {
        if (start < end) row.Marks.Add(new Look.Mark(start - row.Start, end - row.Start, 1, 0));
    }

    /// <summary>落在这一行里的一段，从行首数起。换行符不算：收起来以后两行会并成一行。</summary>
    private static Span Cut(in Look.Row row, int start, int end)
    {
        var (from, to) = (Math.Max(start, row.Start), Math.Min(end, row.End));
        return from < to ? new Span(from - row.Start, to - row.Start) : default;
    }

    private int RowAt(int place)
    {
        // 多半是从前往后问的，先看上次那一行。
        if (rows[near].Start <= place && (near + 1 == rows.Count || rows[near + 1].Start > place)) return near;
        var (low, high) = (0, rows.Count);
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            if (rows[middle].Start <= place) low = middle;
            else high = middle;
        }
        return near = low;
    }

    /// <summary>碰到的几行，至少一行。</summary>
    private Span<Look.Row> Rows(int start, int end)
    {
        var first = RowAt(start);
        var last = first + 1;
        while (last < rows.Count && rows[last].Start < end) last++;
        return rows.All[first..last];
    }
}
