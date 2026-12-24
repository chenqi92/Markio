namespace Markio.Text;

/// <summary>把 <paramref name="Range"/> 换成 <paramref name="Text"/>。</summary>
public readonly record struct TextEdit(Span Range, string Text);

/// <summary>一次按键、一次撤销要改的地方。</summary>
/// <param name="Edits">从后往前，互不重叠，挨个改过去位置不会错。</param>
/// <param name="Carets">改完以后光标都在哪里，从前往后排。空的就让光标跟着原来的字走。</param>
public sealed record TextChange(Values<TextEdit> Edits, Values<Span> Carets)
{
    public TextChange(Values<TextEdit> edits, Span? select = null) : this(edits, select is { } one ? [one] : new Values<Span>()) { }

    /// <summary>只要一个光标的地方用。</summary>
    public Span? Select
    {
        get => Carets.Count > 0 ? Carets[0] : null;
        init => Carets = value is { } one ? [one] : [];
    }
}

/// <summary>有特别意思的按键和按钮。</summary>
public abstract record TextKey
{
    private TextKey() { }

    public static readonly TextKey Enter = new Plain(PlainKey.Enter);
    public static readonly TextKey Backspace = new Plain(PlainKey.Backspace);
    public static readonly TextKey Tab = new Plain(PlainKey.Tab);
    public static readonly TextKey BackTab = new Plain(PlainKey.BackTab);

    public static readonly TextKey Strong = new Plain(PlainKey.Strong);
    public static readonly TextKey Emphasis = new Plain(PlainKey.Emphasis);
    public static readonly TextKey Strike = new Plain(PlainKey.Strike);
    public static readonly TextKey Highlight = new Plain(PlainKey.Highlight);
    public static readonly TextKey Code = new Plain(PlainKey.Code);
    public static readonly TextKey Link = new Plain(PlainKey.Link);

    public static readonly TextKey Body = new Plain(PlainKey.Body);
    public static readonly TextKey Dots = new Plain(PlainKey.Dots);
    public static readonly TextKey Numbers = new Plain(PlainKey.Numbers);
    public static readonly TextKey Tasks = new Plain(PlainKey.Tasks);
    public static readonly TextKey Quote = new Plain(PlainKey.Quote);

    /// <summary>勾上或去掉选区起点那一行的任务。</summary>
    public static readonly TextKey Check = new Plain(PlainKey.Check);

    /// <summary>变成几级标题，已经是了就变回正文。</summary>
    public static TextKey Heading(int level) => new HeadingKey(level);

    /// <summary>另起一段放进去：一张图、一张手写、一个表格。</summary>
    public static TextKey Insert(string block) => new InsertKey(block);

    /// <summary>放进去以后光标停在里面，<paramref name="caret"/> 从 <paramref name="block"/> 的开头数起。</summary>
    public static TextKey Open(string block, int caret) => new InsertKey(block, caret);

    internal enum PlainKey : byte
    {
        Enter, Backspace, Tab, BackTab, Strong, Emphasis, Strike, Highlight, Code, Link, Body, Dots, Numbers, Tasks, Quote, Check,
    }

    internal sealed record Plain(PlainKey Key) : TextKey;

    internal sealed record HeadingKey(int Level) : TextKey;

    internal sealed record InsertKey(string Block, int? Caret = null) : TextKey;
}
