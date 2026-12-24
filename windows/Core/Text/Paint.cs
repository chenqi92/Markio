namespace Markio.Text;

/// <summary>屏幕上要重新涂的几行。</summary>
/// <param name="Ticket">涂完以后屏幕上是哪一次，下次带着它来，只给变了的。</param>
public sealed record Paint(int Ticket, Values<PaintLine> Lines);

/// <summary>
/// 编辑器照着画的样子：每一行是什么，行里哪几个字是什么，哪些标记这会儿收着。
/// </summary>
/// <remarks>
/// 文字还是原文，一个不多一个不少，样子只是附在上面，光标、选区、输入法都不用换算位置。位置一律按 UTF-16 算。
/// </remarks>
/// <param name="Range">含换行符。</param>
public sealed record PaintLine(Span Range, PaintKind Kind)
{
    /// <summary>在几层引用里。</summary>
    public int Quote { get; init; }

    /// <summary>在第几层列表里。同一项后面几行也算，要缩到一样的位置。</summary>
    public int Level { get; init; }

    /// <summary>列表项的第一行才有。</summary>
    public PaintBullet? Bullet { get; init; }

    /// <summary>按起点排好，不出这一行。可以套着：链接里的粗体两样都要。</summary>
    public Values<PaintRun> Runs { get; init; }

    /// <summary>这会儿收起来的几段，互不重叠。换行符不会在里面。</summary>
    public Values<Span> Hidden { get; init; }

    /// <summary>光标碰着、正露出来的标记，画得比正文淡。</summary>
    public Values<Span> Shown { get; init; }

    /// <summary>表格的一行里，每一格的内容在哪里。竖线和两边的空格一直收着，由界面对齐。</summary>
    public Values<PaintCell> Cells { get; init; }
}

public abstract record PaintKind
{
    private PaintKind() { }

    /// <summary>隔开上下两段的空行，画成段距就好。</summary>
    public sealed record Gap : PaintKind { public static readonly Gap It = new(); }

    /// <summary>真的空着的一行，光标可以停在这里写。</summary>
    public sealed record Blank : PaintKind { public static readonly Blank It = new(); }

    public sealed record Body : PaintKind { public static readonly Body It = new(); }

    public sealed record Heading(int Level) : PaintKind;

    /// <summary>代码、图表的内容。</summary>
    public sealed record Code : PaintKind { public static readonly Code It = new(); }

    /// <summary>围栏那一行。</summary>
    public sealed record Fence : PaintKind { public static readonly Fence It = new(); }

    public sealed record Math : PaintKind { public static readonly Math It = new(); }

    /// <summary>画成一张图的公式、图表。光标不在里面时，图画在头一行上，其余几行收着。</summary>
    /// <param name="IsDiagram">图表，不是公式。</param>
    /// <param name="IsFence">围栏那一行。</param>
    public sealed record Drawing(bool IsDiagram, string Source, bool IsFirst, bool IsLast, bool IsFence) : PaintKind
    {
        /// <summary>光标在里面，露着原文。</summary>
        public bool IsOpen { get; init; }
    }

    public sealed record TableHead : PaintKind { public static readonly TableHead It = new(); }

    public sealed record TableRule : PaintKind { public static readonly TableRule It = new(); }

    public sealed record Table : PaintKind { public static readonly Table It = new(); }

    /// <summary>分隔线。</summary>
    public sealed record Rule : PaintKind { public static readonly Rule It = new(); }

    /// <summary>整段只有一张图。</summary>
    /// <param name="Target">解码后的目标。</param>
    /// <param name="Label">说明文字。</param>
    public sealed record Picture(string Target, string Label) : PaintKind;

    /// <summary>提示块的第一行。</summary>
    public sealed record Callout(string Kind) : PaintKind;

    /// <summary>文档开头的属性。</summary>
    public sealed record Front : PaintKind { public static readonly Front It = new(); }

    public sealed record Html : PaintKind { public static readonly Html It = new(); }

    public sealed record Footnote : PaintKind { public static readonly Footnote It = new(); }

    /// <summary>账号块。光标不在里面时整行都收着，由界面遮住。</summary>
    public sealed record Credential : PaintKind { public static readonly Credential It = new(); }
}

public abstract record BulletKind
{
    private BulletKind() { }

    public sealed record Dot : BulletKind { public static readonly Dot It = new(); }

    public sealed record Number : BulletKind { public static readonly Number It = new(); }

    /// <param name="Mark">方括号里那个字的位置，勾选只改它。</param>
    public sealed record Task(bool IsDone, int Mark) : BulletKind;
}

/// <param name="Range">后面的空格也算在内，正文从这里往后开始。</param>
public sealed record PaintBullet(BulletKind Kind, Span Range);

public abstract record RunKind
{
    private RunKind() { }

    public sealed record Strong : RunKind { public static readonly Strong It = new(); }

    public sealed record Emphasis : RunKind { public static readonly Emphasis It = new(); }

    public sealed record Strike : RunKind { public static readonly Strike It = new(); }

    public sealed record Highlight : RunKind { public static readonly Highlight It = new(); }

    public sealed record Code : RunKind { public static readonly Code It = new(); }

    public sealed record Math : RunKind { public static readonly Math It = new(); }

    /// <summary>排得出来的公式。收着的时候画成公式，光标碰到了才露出原文。</summary>
    public sealed record Formula(string Source) : RunKind;

    /// <summary>代码里的几个字。</summary>
    public sealed record Ink(CodeInk Of) : RunKind
    {
        /// <summary>只有五种，不用每个字都新做一个。</summary>
        internal static readonly Ink[] All = [.. Enum.GetValues<CodeInk>().Select(it => new Ink(it))];
    }

    public sealed record Html : RunKind { public static readonly Html It = new(); }

    public sealed record Tag : RunKind { public static readonly Tag It = new(); }

    public sealed record Footnote : RunKind { public static readonly Footnote It = new(); }

    /// <summary>夹在字里的图。</summary>
    public sealed record Image(string Target) : RunKind;

    /// <summary><paramref name="IsExternal"/> 的 <paramref name="Target"/> 是完整网址，其余的交给链接规则去找。</summary>
    public sealed record Link(string Target, string? Anchor, bool IsExternal) : RunKind;
}

public readonly record struct PaintRun(Span Range, RunKind Kind);

public enum CellAlign : byte { Start, Center, End }

public readonly record struct PaintCell(Span Range, CellAlign Align);
