using System.Text.Json.Serialization;

namespace Markio.Text;

/// <summary>一篇文档里除了排版以外，别处要用到的一切。位置按 UTF-16 算。</summary>
/// <param name="Title">属性里的 <c>title</c>，没有就取第一个一级标题，再没有是空的，由调用方用文件名。</param>
/// <param name="Blocks">按出现顺序排好的内容块。搜索和引用出处都以块为单位。</param>
public sealed partial record Analysis(string? Title, FrontMatter? Front, Values<Heading> Headings, Values<Link> Links, Values<Tag> Tags,
    Values<TaskItem> Tasks, Values<Block> Blocks);

/// <summary>文档开头的 YAML 属性。</summary>
/// <param name="Range">含上下两条 <c>---</c>。</param>
public sealed record FrontMatter(Span Range, Values<FrontField> Fields)
{
    /// <summary>重复的键以第一个为准，没有就是空的。</summary>
    public FrontValue? this[string key]
    {
        get
        {
            foreach (var field in Fields)
            {
                if (Fold.Same(field.Key, key)) return field.Value;
            }
            return null;
        }
    }
}

/// <param name="Range">整个字段，从键名到值的末尾，不含行尾换行。</param>
public sealed record FrontField(string Key, FrontValue Value, Span Range);

/// <summary>一个属性的值。</summary>
public abstract record FrontValue
{
    private FrontValue() { }

    public sealed record Bool(bool Value) : FrontValue;

    public sealed record Number(double Value) : FrontValue;

    public sealed record Text(string Value) : FrontValue;

    public sealed record List(Values<string> Items) : FrontValue;

    /// <summary>看不懂的写法原样留着，既不丢也不改。</summary>
    public sealed record Raw(string Value) : FrontValue;
}

/// <param name="Text">去掉标记以后的文字。</param>
/// <param name="Anchor">跳转用的锚点，同一篇里不重复。</param>
public sealed record Heading(int Level, string Text, string Anchor, Span Range);

[JsonConverter(typeof(JsonStringEnumConverter<LinkKind>))]
public enum LinkKind : byte
{
    /// <summary><c>[[目标#标题|显示]]</c></summary>
    [JsonStringEnumMemberName("wiki")] Wiki,
    /// <summary><c>![[目标]]</c></summary>
    [JsonStringEnumMemberName("embed")] Embed,
    /// <summary><c>[显示](目标)</c> 以及引用式链接</summary>
    [JsonStringEnumMemberName("markdown")] Markdown,
    /// <summary><c>![说明](目标)</c></summary>
    [JsonStringEnumMemberName("image")] Image,
    /// <summary><c>&lt;https://…&gt;</c> 或裸网址</summary>
    [JsonStringEnumMemberName("auto")] Auto,
}

/// <param name="Target">解码后的目标，不含 <c>#</c> 后面的部分。同一篇内的 <c>[[#标题]]</c> 这里是空的。</param>
/// <param name="Label">显示出来的文字。</param>
/// <param name="TargetRange">原文里目标那几个字的位置，改链接只替换这一段。引用式链接指向定义处。</param>
/// <param name="IsExternal">网址、邮箱这些站外地址，不归链接规则管。</param>
public sealed record Link(LinkKind Kind, string Target, string? Anchor, string? Label, Span Range, Span TargetRange, bool IsExternal);

/// <param name="Name">不带 <c>#</c>，层级用 <c>/</c> 分隔。</param>
public sealed record Tag(string Name, Span Range);

/// <param name="Mark">方括号里那一个字的位置，勾选只改它。</param>
public sealed record TaskItem(bool IsDone, string Text, Span Range, Span Mark);

[JsonConverter(typeof(JsonStringEnumConverter<BlockKind>))]
public enum BlockKind : byte
{
    [JsonStringEnumMemberName("heading")] Heading,
    [JsonStringEnumMemberName("paragraph")] Paragraph,
    [JsonStringEnumMemberName("list_item")] ListItem,
    [JsonStringEnumMemberName("quote")] Quote,
    [JsonStringEnumMemberName("callout")] Callout,
    [JsonStringEnumMemberName("code")] Code,
    [JsonStringEnumMemberName("table")] Table,
    [JsonStringEnumMemberName("math")] Math,
    [JsonStringEnumMemberName("diagram")] Diagram,
    [JsonStringEnumMemberName("html")] Html,
    [JsonStringEnumMemberName("footnote")] Footnote,
    /// <summary>含账号密码的块。绝不进搜索、分享和发布。</summary>
    [JsonStringEnumMemberName("credential")] Credential,
}

/// <param name="Text">去掉标记以后的纯文字，给搜索和引用用。</param>
/// <param name="Section">所在小节：<see cref="Analysis.Headings"/> 里的下标。第一个标题之前是空的。</param>
public sealed record Block(BlockKind Kind, string Text, int? Section, Span Range, string? Id = null);
