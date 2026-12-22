using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>骨架有了，再认每一块里面的字。</summary>
internal sealed class ChunkBuilder(Units text, Names names)
{
    private readonly InlineParser inline = new(text, names);

    private Sketch sketch = new(0);
    private Chunk chunk = new();

    /// <summary>混在别处的账号块，碰到的都藏起来。位置按整篇算。</summary>
    private Span[] hidden = [];
    private int fence;

    /// <summary>骨架里的下标对应到新的下标。</summary>
    private Pile<int> moved;
    private Pile<int> kept;

    public Chunk Build(Sketch sketch, Span[] hidden)
    {
        (this.sketch, chunk, this.hidden, fence) = (sketch, sketch.Chunk, hidden, 0);
        inline.Enter(chunk, sketch.Start);
        moved.Clear();
        kept.Clear();
        for (var at = 0; at < sketch.Nodes.Count; at++)
        {
            ref var node = ref sketch.Nodes[at];
            if (node.Kind == NodeKind.Table && IsHidden(node))
            {
                moved.AddRepeated(chunk.Nodes.Count, node.Stop - at);
                Add(NodeKind.Credential, node);
                kept.Add(at);
                at = node.Stop - 1;
                continue;
            }
            moved.Add(chunk.Nodes.Count);
            if (Add(at, isFirst: at > 0 && sketch.Nodes[at - 1].Kind == NodeKind.Item)) kept.Add(at);
        }
        moved.Add(chunk.Nodes.Count);
        foreach (var at in kept.All) chunk.Nodes[moved[at]].Stop = moved[sketch.Nodes[at].Stop];
        chunk.Seal();
        return chunk;
    }

    private bool IsHidden(in Node node)
    {
        foreach (var range in hidden)
        {
            if (range.Start < node.End && range.End > node.Start) return true;
        }
        return false;
    }

    private int Add(NodeKind kind, Node node)
    {
        (node.Kind, node.Start, node.End) = (kind, node.Start - sketch.Start, node.End - sketch.Start);
        if (!kind.HoldsBlocks()) (node.From, node.To) = (0, 0);
        chunk.Nodes.Add(node);
        return chunk.Nodes.Count - 1;
    }

    /// <summary><paramref name="isFirst"/> 是列表项里的第一块。返回有没有留下。</summary>
    private bool Add(int at, bool isFirst)
    {
        var node = sketch.Nodes[at];
        // 提示块、脚注的 `From` 不是内容的位置。
        var segments = node.Kind.HoldsBlocks() || node.From >= node.To ? default : sketch.Segments.All[node.From..node.To];
        if (node.Kind.IsLeaf() && IsHidden(node))
        {
            Add(NodeKind.Credential, node);
            return true;
        }
        switch (node.Kind)
        {
            case NodeKind.Code: AddCode(at, segments); break;
            case NodeKind.Math: AddLiteral(Add(NodeKind.Math, node), segments, trimsEnd: true); break;
            case NodeKind.Html: AddLiteral(Add(NodeKind.Html, node), segments); break;
            case NodeKind.Paragraph when isFirst:
                if (!segments.IsEmpty && TaskIn(segments[0]) is var (isDone, mark, next))
                {
                    ref var item = ref chunk.Nodes.Last;
                    (item.Kind, item.Detail, item.From) = (NodeKind.Task, (byte)(isDone ? 1 : 0), mark - sketch.Start);
                    if (next < segments[0].To) segments[0] = segments[0] with { From = next };
                    else segments = segments[1..];
                    if (segments.IsEmpty) return false;
                    node.Start = segments[0].From;
                }
                Add(node.Kind, node);
                inline.Parse(segments);
                break;
            case NodeKind.Paragraph or NodeKind.Heading or NodeKind.CalloutTitle or NodeKind.Cell:
                Add(node.Kind, node);
                inline.Parse(segments);
                break;
            default: Add(node.Kind, node); break;
        }
        return true;
    }

    /// <summary><c>[ ] </c> 或 <c>[x] </c>：勾没勾，方括号里那个字的位置，后面从哪里开始。</summary>
    private (bool IsDone, int Mark, int Next)? TaskIn(in Segment line)
    {
        var (from, length) = (line.From, line.To - line.From);
        if (length < 3 || text[from] != '[' || text[from + 2] != ']' || length > 3 && !IsBlank(text[from + 3])) return null;
        var isDone = Lower(text[from + 1]) == 'x';
        if (!isDone && !IsBlank(text[from + 1])) return null;
        if (isDone)
        {
            // 真有一个叫 x 的定义时，`[x]` 是链接。
            chunk.Ask("x");
            if (names.Links.ContainsKey("x")) return null;
        }
        return (isDone, from + 1, text.SkipBlanks(from + 3, line.To));
    }

    private void AddCode(int at, ReadOnlySpan<Segment> segments)
    {
        var node = sketch.Nodes[at];
        // 藏起来的代码块不会走到这里，它们的围栏要跳过去，后面的才对得上。
        while (fence < sketch.Fences.Count && sketch.Fences[fence].Node < at) fence++;
        if (fence >= sketch.Fences.Count || sketch.Fences[fence].Node != at)
        {
            // 缩进出来的代码，结尾的空行不算。
            while (!segments.IsEmpty && text.SkipBlanks(segments[^1].From, segments[^1].To) == segments[^1].To) segments = segments[..^1];
            AddLiteral(Add(NodeKind.Indented, node), segments);
            return;
        }
        var info = sketch.Fences[fence].Info;
        var words = Entity.Unescape(text, info.Start, info.End);
        if (Credential.IsNamed(new Units(words), 0, words.Length))
        {
            Add(NodeKind.Credential, node);
            return;
        }
        var kind = Fold.Lower(Language(words)) switch
        {
            "mermaid" or "chart" or "charts" or "markio-chart" or "dot" or "graphviz" or "plantuml" or "puml" => NodeKind.Diagram,
            "math" => NodeKind.Math,
            _ => NodeKind.Code,
        };
        AddLiteral(Add(kind, node), segments);
    }

    private static string Language(string info)
    {
        foreach (var sign in " \t{")
        {
            if (Words.Find(info, sign) is >= 0 and var end) info = info[..end];
        }
        return info;
    }

    /// <summary>几行接起来，最后没有换行。</summary>
    private void AddLiteral(int at, ReadOnlySpan<Segment> segments, bool trimsEnd = false)
    {
        if (segments.IsEmpty) return;
        ref var node = ref chunk.Nodes[at];
        if (Content.IsContiguous(segments, text))
        {
            var (start, end) = (segments[0].From, segments[^1].To);
            while (trimsEnd && end > start && IsSpace(text[end - 1])) end--;
            (node.From, node.To) = (start - sketch.Start, end - sketch.Start);
            return;
        }
        var from = chunk.Pool.Count;
        for (var index = 0; index < segments.Length; index++)
        {
            if (index > 0) chunk.Pool.Add('\n');
            chunk.Pool.AddRepeated(' ', segments[index].Pad);
            chunk.Pool.AddRange(text.Slice(segments[index].From, segments[index].To));
        }
        while (trimsEnd && chunk.Pool.Count > from && IsSpace(chunk.Pool.Last)) chunk.Pool.Pop();
        (node.IsPooled, node.From, node.To) = (true, from, chunk.Pool.Count);
    }
}
