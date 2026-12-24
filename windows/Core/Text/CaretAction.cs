namespace Markio.Text;

/// <summary>往哪里走。删到哪里也用它。</summary>
public enum CaretStep { Left, Right, Up, Down, Top, Bottom, WordLeft, WordRight, LineStart, LineEnd }

/// <summary>源码视图里能对光标做的事。</summary>
public abstract record CaretAction
{
    private CaretAction() { }

    public sealed record Move(CaretStep Step) : CaretAction;

    /// <summary>按住 Shift 走：光标动，另一头不动。</summary>
    public sealed record Select(CaretStep Step) : CaretAction;

    /// <summary>键盘上打的。单个的括号、引号自动成对，选中了就包起来。</summary>
    public sealed record Type(string Words) : CaretAction;

    /// <summary>原样放进去。几行正好对几个光标，就一行一个。</summary>
    public sealed record Paste(string Words) : CaretAction;

    /// <summary>有选中的只删选中的。</summary>
    public sealed record Delete(CaretStep Step) : CaretAction;

    /// <summary>从一个角拖到另一个角，行和列都从 0 数起，列可以超过这一行的长短。</summary>
    public sealed record Box(int Line, int Column, int ToLine, int ToColumn) : CaretAction;

    public static readonly CaretAction Enter = new Plain(PlainAction.Enter);
    public static readonly CaretAction Tab = new Plain(PlainAction.Tab);
    public static readonly CaretAction BackTab = new Plain(PlainAction.BackTab);

    /// <summary>每个光标的上一行、下一行也加一个。</summary>
    public static readonly CaretAction AddAbove = new Plain(PlainAction.AddAbove);
    public static readonly CaretAction AddBelow = new Plain(PlainAction.AddBelow);

    /// <summary>没选中就选中光标挨着的词，选中了就把下一处一样的也选上。</summary>
    public static readonly CaretAction Next = new Plain(PlainAction.Next);

    /// <summary>一样的全选上。</summary>
    public static readonly CaretAction All = new Plain(PlainAction.All);

    /// <summary>跨几行的选区拆成每行一个。</summary>
    public static readonly CaretAction Split = new Plain(PlainAction.Split);

    /// <summary>回到一个。本来就是一个的，不再选着。</summary>
    public static readonly CaretAction Single = new Plain(PlainAction.Single);

    /// <summary>全选。</summary>
    public static readonly CaretAction Everything = new Plain(PlainAction.Everything);

    /// <summary>会不会改字。只看不改的时候，会的都不给做。</summary>
    public bool IsWriting => this is Type or Paste or Delete or Plain { Action: PlainAction.Enter or PlainAction.Tab or PlainAction.BackTab };

    internal enum PlainAction : byte { Enter, Tab, BackTab, AddAbove, AddBelow, Next, All, Split, Single, Everything }

    internal sealed record Plain(PlainAction Action) : CaretAction;
}
