namespace Markio.Text;

/// <summary>按行认出块的结构。从一个顶层块的开头起，到下一个顶层块为止。</summary>
internal sealed partial class BlockParser(Units text)
{
    /// <summary>列表和脚注最多套这么多层，再深的当普通文字。</summary>
    private const int Deepest = 100;

    private Sketch sketch = new(0);
    private LineCursor line = new(text);

    /// <summary>还没结束的块，从外到里。</summary>
    private Pile<Open> opens;

    /// <summary>新的块放在前几层里面。</summary>
    private int depth;

    /// <summary>正在的这张表格每一列怎么对齐。</summary>
    private List<CellAlign> aligns = [];

    /// <summary>已经有过一块了，再开始一块就是下一个顶层块。</summary>
    private bool isBegun;
    private bool isOver;

    /// <summary>上一行的开头和结尾。</summary>
    private (int Start, int End) last;

    /// <summary><c>- - - x</c> 每一层都想当分隔线，扫过一次不成就不再扫。</summary>
    private int noRuleBefore;

    /// <summary>这一层里面，到 <c>End</c> 为止都没有能配上的 <c>$$</c>。最外面是 -1。</summary>
    private (int Node, int End)? unclosedMath;

    private readonly List<Stray> openers = [];

    /// <param name="Line">从哪一行开始的。</param>
    /// <param name="Width">列表项：后面的行要缩进多少。围栏：围栏自己缩进了多少。</param>
    /// <param name="Mark">列表符号、围栏字符；HTML 块是第几类。</param>
    /// <param name="Length">围栏长度，0 是缩进出来的代码。</param>
    private record struct Open(int Node, NodeKind Kind, int Line, int Width = 0, char Mark = '\0', int Length = 0)
    {
        /// <summary>里面最后一块到哪里，空的是里面还没有东西。</summary>
        public int? ChildEnd { get; set; }

        /// <summary>试过不是表格，后面的行不用再试。</summary>
        public bool IsTried { get; set; }
    }

    public Sketch Parse(int start)
    {
        (sketch, isOver, isBegun, depth) = (new Sketch(start), false, false, 0);
        (line.Next, last) = (start, (-1, start));
        if (unclosedMath is { Node: >= 0 }) unclosedMath = null;
        do
        {
            line.Read();
            ReadLine();
            if (isOver)
            {
                line.Next = line.Start;
                break;
            }
            if (Credential.Opener(text, line.Start, line.End) is { } opener) openers.Add(opener);
            last = (line.Start, line.End);
        }
        while (line.Next < text.Count);
        CloseTo(0);
        sketch.Chunk.Length = line.Next - start;
        if (openers.Count > 0)
        {
            sketch.Chunk.Strays = Credential.Strays(openers, sketch);
            openers.Clear();
        }
        return sketch;
    }

    private void ReadLine()
    {
        if (Match(opens.Count) is not { } matched) return;
        (depth, noRuleBefore) = (matched, 0);
        var isAll = matched == opens.Count;
        var wasParagraph = !opens.IsEmpty && opens.Last.Kind == NodeKind.Paragraph;
        // `> [!note]` 下一行直接写字，也算提示块里的。
        var wasCallout = !opens.IsEmpty && opens.Last is { Kind: NodeKind.Callout, ChildEnd: null } && opens.Last.Line == last.Start;
        var mayBeLazy = !isAll && !line.IsBlank && (wasParagraph || wasCallout);
        var isNew = false;
        while (Container is not (NodeKind.Code or NodeKind.Math or NodeKind.Html or NodeKind.Comment) && StartBlock(isLazy: !isNew && (wasParagraph || mayBeLazy)))
        {
            if (isOver) return;
            isNew = true;
            if (Container == NodeKind.Paragraph) break;
        }
        if (mayBeLazy && !isNew)
        {
            // 省掉了 `>` 或缩进的下一行，还算上面那一段。
            depth = opens.Count;
            if (wasCallout) Push(NodeKind.Paragraph, line.Head);
        }
        else CloseTo(depth);
        Fill();
    }

    private NodeKind Container => depth == 0 ? NodeKind.None : opens[depth - 1].Kind;

    /// <summary>这一行还在前 <paramref name="limit"/> 层的哪几层里面。空的是整行都用完了。</summary>
    private int? Match(int limit, bool looksAhead = false)
    {
        for (var at = 0; at < limit; at++)
        {
            var open = opens[at];
            switch (open.Kind)
            {
                case NodeKind.Quote or NodeKind.Callout:
                    if (!line.SkipQuoteMark()) return at;
                    break;
                case NodeKind.Item:
                    if (line.Indent >= open.Width) line.SkipColumns(open.Width);
                    else if (line.IsBlank && (open.ChildEnd is not null || opens.Count > at + 1 || looksAhead)) line.SkipTo(line.Head);
                    else return at;
                    break;
                case NodeKind.Footnote:
                    if (line.Indent >= 4) line.SkipColumns(4);
                    else if (!line.IsBlank) return at;
                    break;
                case NodeKind.Code when open.Length == 0:
                    if (line.Indent >= 4) line.SkipColumns(4);
                    else if (line.IsBlank) line.SkipTo(line.Head);
                    else return at;
                    break;
                case NodeKind.Code or NodeKind.Math:
                    if (Closes(open))
                    {
                        CloseFence();
                        return null;
                    }
                    for (var left = open.Width; left > 0; left--) line.SkipBlank();
                    break;
                case NodeKind.Paragraph when line.IsBlank:
                case NodeKind.Table when line.IsBlank || line.HeadUnit == '|' && line.IsBlankFrom(line.Head + 1):
                case NodeKind.Html when line.IsBlank && open.Mark >= 6:
                    return at;
            }
        }
        return limit;
    }

    private bool Closes(in Open open)
    {
        if (open.Kind == NodeKind.Math) return line.IsMathFence;
        if (line.Indent >= 4 || line.HeadUnit != open.Mark) return false;
        var length = text.Run(open.Mark, line.Head);
        return length >= open.Length && line.IsBlankFrom(line.Head + length);
    }

    private void CloseFence()
    {
        var open = opens.Last;
        if (open.Kind == NodeKind.Code) sketch.Fences.Last.IsClosed = true;
        sketch.Nodes[open.Node].End = line.End;
        CloseTo(opens.Count - 1);
    }

    /// <summary>没有新的块了，这一行剩下的字放进最里面那一块。</summary>
    private void Fill()
    {
        switch (opens.IsEmpty ? NodeKind.None : opens.Last.Kind)
        {
            case NodeKind.Code or NodeKind.Math:
                // 围栏那一行自己不是内容。
                if (opens.Last.Line == line.Start && (opens.Last.Kind == NodeKind.Math || opens.Last.Length > 0)) return;
                AddLiteral();
                break;
            case NodeKind.Html:
                AddLiteral();
                if (HtmlScan.Closes(opens.Last.Mark, text, line.Head, line.End)) CloseTo(opens.Count - 1);
                break;
            case NodeKind.Comment:
                sketch.Nodes[opens.Last.Node].End = line.End;
                if (opens.Last.Line != line.Start && FindPercentClose(text, line.Head, line.End) >= 0) CloseTo(opens.Count - 1);
                break;
            case NodeKind.Paragraph:
                if (!line.IsBlank) AddText();
                break;
            default:
                if (line.IsBlank) break;
                Push(NodeKind.Paragraph, line.Head);
                if (!isOver) AddText();
                break;
        }
    }

    private void AddText() => Add(new Segment(line.Head, line.End));

    /// <summary>代码这些，缩进也是内容。</summary>
    private void AddLiteral() => Add(new Segment(line.Offset + (line.Pad > 0 ? 1 : 0), line.End, line.Pad));

    private void Add(Segment segment)
    {
        ref var node = ref sketch.Nodes[opens.Last.Node];
        // 前面几行都是链接的定义，正文从这里才开始。
        if (node.Kind == NodeKind.Paragraph && node.From == sketch.Segments.Count) node.Start = segment.From;
        sketch.Segments.Add(segment);
        node.To = sketch.Segments.Count;
        if (!line.IsBlank) node.End = line.End;
    }

    /// <summary>在第 <see cref="depth"/> 层里面开始一块。前面放不下它的都先结束。</summary>
    private void Push(NodeKind kind, int start, int width = 0, char mark = '\0', int length = 0)
    {
        if (!Prepare(kind)) return;
        Append(kind, start, line.End);
        opens.Add(new Open(sketch.Nodes.Count - 1, kind, line.Start, width, mark, length));
        depth++;
    }

    /// <summary>只有一行、马上就结束的块。</summary>
    private void AddLeaf(NodeKind kind, int start, Span content, byte detail = 0)
    {
        if (!Prepare(kind)) return;
        Append(kind, start, line.End, detail);
        if (content.Length > 0) sketch.Segments.Add(new Segment(content.Start, content.End));
        Seal(sketch.Nodes.Count - 1);
        line.SkipTo(line.End);
    }

    private bool Prepare(NodeKind kind)
    {
        CloseTo(depth);
        while (!opens.IsEmpty)
        {
            var outer = opens.Last.Kind;
            if (outer == NodeKind.List ? kind == NodeKind.Item : outer.HoldsBlocks()) break;
            CloseTo(opens.Count - 1);
        }
        depth = opens.Count;
        isOver = opens.IsEmpty && isBegun;
        isBegun = true;
        return !isOver;
    }

    private void Append(NodeKind kind, int start, int end, byte detail = 0) =>
        sketch.Nodes.Add(new Node(kind, start, end, sketch.Segments.Count, sketch.Segments.Count, detail));

    /// <summary>这一块后面不会再有内容了。</summary>
    private void Seal(int at)
    {
        ref var node = ref sketch.Nodes[at];
        (node.Stop, node.To) = (sketch.Nodes.Count, sketch.Segments.Count);
        if (!opens.IsEmpty) opens.Last.ChildEnd = node.End;
    }

    /// <summary>只留外面 <paramref name="count"/> 层，里面的都结束。</summary>
    private void CloseTo(int count)
    {
        while (opens.Count > count)
        {
            var open = opens.Pop();
            ref var node = ref sketch.Nodes[open.Node];
            switch (open.Kind)
            {
                case NodeKind.List or NodeKind.Item or NodeKind.Footnote:
                    if (open.ChildEnd is { } end) node.End = end;
                    break;
                case NodeKind.Quote or NodeKind.Callout:
                    node.End = Math.Max(last.End, node.Start);
                    break;
                case NodeKind.Paragraph when !SettleDefinitions(open.Node, out var stop):
                    sketch.Nodes.Pop();
                    if (!opens.IsEmpty) opens.Last.ChildEnd = stop;
                    continue;
            }
            node.Stop = sketch.Nodes.Count;
            if (!opens.IsEmpty) opens.Last.ChildEnd = node.End;
        }
    }

    /// <summary>
    /// 段落开头的链接定义拿出来，剩下的才是正文。返回还有没有正文，<paramref name="end"/> 是定义到哪里为止。
    /// </summary>
    private bool SettleDefinitions(int at, out int end)
    {
        end = 0;
        var first = sketch.Nodes[at].From;
        if (first >= sketch.Segments.Count || text[sketch.Segments[first].From] != '[') return true;
        // `[[双链]]`、`[ ] 任务` 打头的段落多得多，先看一眼就能放过。
        var head = sketch.Segments[first];
        var look = head.From + 1;
        while (look < head.To && text[look] is not (']' or '[')) look += text[look] == '\\' ? 2 : 1;
        if (look < head.To && (text[look] == '[' || text[look + 1] != ':')) return true;

        var content = new Content();
        content.Fill(sketch.Segments.All[first..], text);
        var units = content.Units;
        var lines = 0;
        for (var from = 0; from < units.Count && units[from] == '[' && LinkScan.Definition(units, from) is { } found; from = found.End)
        {
            lines += units.Slice(from, found.End).Count('\n');
            end = sketch.Segments[first + lines - 1].To;
            var start = content.Origin(found.From);
            var url = Entity.Unescape(units, found.From, found.To);
            var place = Target.Place(text, start, found.To > found.From ? content.Origin(found.To - 1) + 1 : start, url);
            sketch.Chunk.Definitions.Add(new Definition(found.Key, Target.Of(url), place.Shifted(-sketch.Start)));
        }
        if (lines == 0) return true;
        ref var node = ref sketch.Nodes[at];
        node.From += lines;
        if (first + lines >= sketch.Segments.Count) return false;
        node.Start = sketch.Segments[first + lines].From;
        return true;
    }
}
