namespace Markio.Text;

/// <summary>语法树里的一个节点是什么。</summary>
internal enum NodeKind : byte
{
    None,

    Paragraph,
    /// <summary><see cref="Node.Detail"/> 是几级。</summary>
    Heading,
    Quote,
    /// <summary><see cref="Node.From"/> 是 <see cref="Chunk.Names"/> 里的类型名。</summary>
    Callout,
    CalloutTitle,
    List,
    Item,
    /// <summary><see cref="Node.Detail"/> 是 1 就是勾上了，<see cref="Node.From"/> 是方括号里那个字的位置。</summary>
    Task,
    Table,
    HeadRow,
    Row,
    /// <summary><see cref="Node.Detail"/> 是 <see cref="CellAlign"/>。</summary>
    Cell,
    Code,
    /// <summary>缩进出来的代码，没有围栏。</summary>
    Indented,
    Diagram,
    Math,
    Html,
    Rule,
    Credential,
    /// <summary><see cref="Node.From"/> 是 <see cref="Chunk.Names"/> 里的名字。</summary>
    Footnote,
    Comment,
    BlockId,

    Text,
    SoftBreak,
    HardBreak,
    Escape,
    CodeSpan,
    MathSpan,
    /// <summary>写在字里的 <c>$$…$$</c>。</summary>
    DisplaySpan,
    HtmlSpan,
    CommentSpan,
    BlockIdSpan,
    Strong,
    Emphasis,
    Strike,
    Highlight,
    /// <summary><see cref="Node.From"/> 是 <see cref="Chunk.Links"/> 里的下标。</summary>
    Link,
    FootnoteMark,
}

internal static class NodeKinds
{
    /// <summary>里面可以再放段落、列表这些。</summary>
    public static bool HoldsBlocks(this NodeKind kind) =>
        kind is NodeKind.Quote or NodeKind.Callout or NodeKind.Item or NodeKind.Task or NodeKind.Footnote;

    /// <summary>里面直接放文字的块。</summary>
    public static bool IsLeaf(this NodeKind kind) => kind is NodeKind.Paragraph or NodeKind.Heading or NodeKind.CalloutTitle or NodeKind.Table
        or NodeKind.Code or NodeKind.Indented or NodeKind.Diagram or NodeKind.Math or NodeKind.Html or NodeKind.Credential or NodeKind.Comment or NodeKind.BlockId;
}

/// <summary>语法树的一个节点。整棵树按出现的先后排成一列，嵌套再深也不用递归。</summary>
/// <param name="Start">原文里的位置，从这一块的开头数起。</param>
/// <param name="From">文字内容在哪里。链接、脚注、提示块是 <see cref="Chunk.Links"/>、<see cref="Chunk.Names"/> 里的下标。</param>
internal record struct Node(NodeKind Kind, int Start, int End, int From = 0, int To = 0, byte Detail = 0)
{
    /// <summary>后代到哪个下标为止，不含。</summary>
    public int Stop { get; set; }

    /// <summary>内容不是照抄原文的（解过实体、去过缩进），<c>From</c> 到 <c>To</c> 指的是 <see cref="Chunk.Pool"/> 的一段。</summary>
    public bool IsPooled { get; set; }
}

/// <param name="Place">目标在原文里的位置，从这一块的开头数起。</param>
/// <param name="Label">双链里写明的显示文字。普通链接的显示文字在子节点里。</param>
/// <param name="Definition">引用式链接用的名字，目标写在定义那里。</param>
internal sealed record LinkNode(LinkKind Kind, Target Target, Span Place = default, string? Label = null, string? Definition = null)
{
    private static readonly string[] Pictures = ["png", "jpg", "jpeg", "gif", "webp", "avif", "heic", "svg", "bmp"];

    /// <summary>双链显示成什么字。</summary>
    public string Shown => Label ?? (Target.Anchor is null ? Target.Path : Target.Path.Length == 0 ? Target.Anchor : $"{Target.Path} > {Target.Anchor}");

    /// <summary>是图片，或者嵌进来的图片文件，就给出目标。</summary>
    public string? Picture
    {
        get
        {
            var place = Target.IsExternal ? Target.Url : Target.Path;
            if (Kind == LinkKind.Image) return place;
            if (Kind != LinkKind.Embed) return null;
            var dot = Words.FindLast(place, '.');
            return dot >= 0 && Pictures.Contains(Fold.Lower(place[(dot + 1)..])) ? place : null;
        }
    }
}

/// <summary>一条引用式链接的定义。</summary>
/// <param name="Place">从这一块的开头数起。</param>
internal sealed record Definition(string Name, Target Target, Span Place);

/// <summary>看起来是账号块开头的一行。</summary>
/// <param name="At">围栏的位置。</param>
internal readonly record struct Stray(int At, char Mark, int Length);

/// <summary>
/// 顶层的一块，连同后面的空行。位置都从自己的开头数起，前面增减了字也不用动它。
/// </summary>
/// <remarks>
/// 每一块从头解析都是同一个结果，和前面写了什么无关：改一个字只要重算碰到的那一两块。例外只有三样，都记在这里：没有结尾的
/// <c>$$</c>、引用的名字、混在别处的账号块。
/// </remarks>
internal sealed class Chunk
{
    public Pile<Node> Nodes;
    public Pile<LinkNode> Links;
    public Pile<string> Names;
    public Pile<char> Pool;

    public int Length;

    /// <summary>这里有一个 <c>$$</c> 到文末也没有结尾，后面补上了结尾就要重算。</summary>
    public bool HasOpenMath;

    public Pile<Definition> Definitions;

    /// <summary>脚注的名字。</summary>
    public Pile<string> Notes;

    /// <summary>没写对的账号块从哪里开始。</summary>
    public Stray[] Strays = [];

    public Front? Front;

    private HashSet<string>? asked;
    private Look? look;

    /// <summary>算过样子没有。</summary>
    public bool IsPainted => look is not null;

    /// <summary>记下查过哪个名字，脚注的前面带 <c>^</c>。</summary>
    public void Ask(string name) => (asked ??= new HashSet<string>(Fold.Comparer.It)).Add(name);

    public bool HasAsked(HashSet<string> names) => asked is not null && asked.Overlaps(names);

    /// <summary>这一块画出来的样子，用到时才算。<paramref name="source"/> 是这一块自己的原文。</summary>
    public Look LookIn(Units source) => look ??= new LookBuilder(this, source).Build();

    /// <summary>节点的文字内容，<paramref name="source"/> 从这一块的开头数起。</summary>
    public Units Read(in Node node, Units source) =>
        node.IsPooled ? new Units(Pool.Raw, node.From, node.To - node.From) : source.Part(node.From, node.To - node.From);

    /// <summary>整段只有一个 <c>$$…$$</c>。</summary>
    public bool IsFormula(int at) =>
        Nodes[at].Kind == NodeKind.Paragraph && Nodes[at].Stop == at + 2 && Nodes[at + 1].Kind == NodeKind.DisplaySpan;

    /// <summary>不会再加东西了。</summary>
    public void Seal()
    {
        Nodes.Trim();
        Links.Trim();
        Names.Trim();
        Pool.Trim();
    }
}
