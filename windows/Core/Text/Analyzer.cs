namespace Markio.Text;

public sealed partial record Analysis
{
    /// <summary>解析一篇文档。账号块只留下位置，内容不会出现在结果的任何地方。</summary>
    public static Analysis Analyze(string text) => new Analyzer(new Document(text)).Read();
}

/// <summary>从一篇文档里取出标题、链接、标签、任务和内容块。</summary>
internal sealed class Analyzer(Document document)
{
    private readonly Units text = document.Text;
    private readonly Anchors anchors = new();

    private string? title;
    private readonly List<Heading> headings = [];
    private readonly List<Link> links = [];
    private readonly List<Tag> tags = [];
    private readonly List<TaskItem> tasks = [];
    private readonly List<Block> blocks = [];

    /// <summary>引用式链接的目标写在哪里。</summary>
    private readonly Dictionary<string, Span> places = new(Fold.Comparer.It);

    /// <summary>正在哪个小节里。</summary>
    private int? section;

    /// <summary>离得最近的容器决定段落算哪一类。</summary>
    private BlockKind? container;

    /// <summary>进容器之前的状态，出来时还原。</summary>
    private readonly Stack<(int Stop, int? Section, BlockKind? Container)> frames = [];

    /// <summary>正在读的这一块，和它在整篇里的起点。</summary>
    private Chunk chunk = new();
    private int start;

    public Analysis Read()
    {
        for (var index = 0; index < document.Chunks.Length; index++)
        {
            foreach (var it in document.Chunks[index].Definitions.All) places.TryAdd(it.Name, it.Place.Shifted(document.Starts[index]));
        }
        var front = document.Front;
        if (front is not null) ReadFront(front);
        for (var index = 0; index < document.Chunks.Length; index++)
        {
            (chunk, start) = (document.Chunks[index], document.Starts[index]);
            ReadChunk(new PlainText(chunk, document.Local(index)));
        }
        return new Analysis(title, front?.Matter, [.. headings], [.. links], [.. tags], [.. tasks], [.. blocks]);
    }

    private void ReadFront(Front front)
    {
        foreach (var item in front.Tags(text))
        {
            if (Tags.Normalize(item.Text) is { } name) tags.Add(new Tag(name, item.Inner));
        }
        // 题目按原文取，`title: 2026` 也是题目。
        if (front.Find("title") is not { } entry) return;
        var words = entry.Value switch
        {
            FrontValue.Text it => it.Value.Trim(),
            FrontValue.Number or FrontValue.Bool => text.Text(entry.Place),
            _ => "",
        };
        if (words.Length > 0) title = words;
    }

    private void ReadChunk(PlainText plain)
    {
        // 到这个下标为止都在链接的文字里，那里的井号不算标签；都在图片的说明里，再套的图不会显示。
        var (linkStop, imageStop) = (0, 0);
        for (var at = 0; at < chunk.Nodes.Count; at++)
        {
            while (frames.TryPeek(out var frame) && frame.Stop <= at) Leave();
            var node = chunk.Nodes[at];
            switch (node.Kind)
            {
                case NodeKind.Quote: Enter(node, BlockKind.Quote); break;
                case NodeKind.Callout: Enter(node, BlockKind.Callout); break;
                case NodeKind.Footnote: Enter(node, BlockKind.Footnote); break;
                case NodeKind.Item: Enter(node, BlockKind.ListItem); break;
                case NodeKind.Task:
                    Enter(node, BlockKind.ListItem);
                    AddTask(at, plain);
                    break;
                case NodeKind.Heading: AddHeading(at, plain); break;
                case NodeKind.Link:
                    var link = chunk.Links[node.From];
                    AddLink(link, node, LabelOf(link, at, at < imageStop, plain));
                    linkStop = Math.Max(linkStop, node.Stop);
                    if (link.Kind == LinkKind.Image) imageStop = Math.Max(imageStop, node.Stop);
                    break;
                case NodeKind.Text when at >= linkStop:
                    for (var place = start + node.Start; Tags.Next(text, ref place, start + node.End) is { } tag;)
                    {
                        tags.Add(new Tag(text.Text(tag.Start + 1, tag.End), tag));
                    }
                    break;
                case NodeKind.HtmlSpan: AddHtmlLinks(node); break;
                case NodeKind.Html:
                    var html = chunk.Read(node, text.Part(start, chunk.Length));
                    AddBlock(BlockKind.Html, HtmlScan.Words(html, 0, html.Count), node);
                    AddHtmlLinks(node);
                    break;
                case NodeKind.Table: AddBlock(BlockKind.Table, plain.Of(at), node); break;
                case NodeKind.Code or NodeKind.Indented: AddBlock(BlockKind.Code, plain.Of(at), node); break;
                case NodeKind.Math: AddBlock(BlockKind.Math, plain.Of(at), node); break;
                case NodeKind.Diagram: AddBlock(BlockKind.Diagram, plain.Of(at), node); break;
                case NodeKind.Credential: AddBlock(BlockKind.Credential, "", node); break;
                case NodeKind.BlockId:
                    var blockName = chunk.Names[node.From];
                    if (blocks.Count > 0 && blocks[^1].Id is null) blocks[^1] = blocks[^1] with { Id = blockName };
                    break;
                case NodeKind.Paragraph or NodeKind.CalloutTitle:
                    if (chunk.IsFormula(at)) AddBlock(BlockKind.Math, plain.Of(at).Trim(), node);
                    else AddBlock(container ?? BlockKind.Paragraph, plain.Of(at), node, BlockIdIn(at));
                    break;
            }
        }
        while (frames.Count > 0) Leave();
    }

    private string? BlockIdIn(int at)
    {
        var local = text.Part(start, chunk.Length);
        for (var k = at + 1; k < chunk.Nodes[at].Stop; k++)
        {
            if (chunk.Nodes[k].Kind == NodeKind.BlockIdSpan)
            {
                var raw = chunk.Read(chunk.Nodes[k], local);
                var str = raw.Text(0, raw.Count);
                if (str.Length > 0) return str;
            }
        }
        return null;
    }

    private void Enter(in Node node, BlockKind kind)
    {
        frames.Push((node.Stop, section, container));
        container = kind;
    }

    private void Leave() => (_, section, container) = frames.Pop();

    /// <summary>在整篇里的位置，结尾的空白不算。</summary>
    private Span Trimmed(int from, int to)
    {
        while (to > from && Letter.IsWhite(text[start + to - 1])) to--;
        return new Span(start + from, start + to);
    }

    private void AddBlock(BlockKind kind, string words, in Node node, string? id = null) =>
        blocks.Add(new Block(kind, words, section, Trimmed(node.Start, node.End), id));

    private void AddHeading(int at, PlainText plain)
    {
        var node = chunk.Nodes[at];
        var (words, anchor) = (plain.Of(at), anchors.Assign(plain.Of(at, isAnchor: true)));
        // 引用、列表里的标题不是这篇的结构，不拿来当题目。
        if (node.Detail == 1 && frames.Count == 0 && title is null && words.Trim() is { Length: > 0 } name) title = name;
        section = headings.Count;
        headings.Add(new Heading(node.Detail, words, anchor, Trimmed(node.Start, node.End)));
        AddBlock(BlockKind.Heading, words, node, BlockIdIn(at));
    }

    /// <summary>任务的文字只取它自己那一段，不含下面的子任务。</summary>
    private void AddTask(int at, PlainText plain)
    {
        var node = chunk.Nodes[at];
        // 方括号后面可能什么都没写。
        var (words, end) = ("", node.From + 2);
        if (at + 1 < node.Stop && chunk.Nodes[at + 1].Kind is NodeKind.Paragraph or NodeKind.Heading) (words, end) = (plain.Of(at + 1), chunk.Nodes[at + 1].End);
        tasks.Add(new TaskItem(node.Detail == 1, words, Trimmed(node.Start, end), new Span(start + node.From, start + node.From + 1)));
    }

    private static string? LabelOf(LinkNode link, int at, bool isNested, PlainText plain) => link.Kind switch
    {
        LinkKind.Wiki or LinkKind.Embed => link.Label,
        LinkKind.Auto => null,
        // 一层套一层时每层都取一遍文字会越来越慢。
        LinkKind.Image when isNested => null,
        _ => plain.Of(at),
    };

    private void AddLink(LinkNode link, in Node node, string? label)
    {
        var place = link.Definition is null ? link.Place.Shifted(start) : places.GetValueOrDefault(link.Definition);
        links.Add(new Link(link.Kind, link.Target.Path, link.Target.Anchor, string.IsNullOrWhiteSpace(label) ? null : label,
            new Span(start + node.Start, start + node.End), place, link.Target.IsExternal));
    }

    private void AddHtmlLinks(in Node node) => HtmlScan.Links(text, start + node.Start, start + node.End, links.Add);
}
