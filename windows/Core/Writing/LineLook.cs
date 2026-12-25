using Markio.Design;
using Markio.Text;

namespace Markio.Writing;

/// <summary>几个字的样子。</summary>
/// <param name="Spacing">每个字后面多空多少。</param>
/// <param name="IsHidden">收着，不占地方。</param>
public readonly record struct TextLook(
    string Face, double Size, int Weight, Tone Ink, double Spacing = 0, bool IsLeaning = false, bool IsStruck = false, bool IsHidden = false, bool IsUnderlined = false);

/// <summary>一段字和它的样子，位置从行首算起。</summary>
public readonly record struct Dressed(Span Range, TextLook Look);

/// <summary>垫在字底下的颜色：荧光、行内代码。</summary>
public readonly record struct Wash(Span Range, Use Use, double Size);

/// <summary>中文的强调点在字下面，不把字弄斜。</summary>
public readonly record struct Dots(Span Range, double Size, Tone Ink);

/// <summary>点了去哪里。<paramref name="Anchor"/> 是要翻到哪个标题。</summary>
public sealed record Goal(string Target, string? Anchor, bool IsExternal);

public readonly record struct Lead(Span Range, Goal Goal);

/// <summary>连成一片的几行共用一块底，或者一条竖线。</summary>
public abstract record Block
{
    private Block() { }

    public sealed record Code : Block { public static readonly Code It = new(); }

    public sealed record Front : Block { public static readonly Front It = new(); }

    public sealed record Credential : Block { public static readonly Credential It = new(); }

    public sealed record Table : Block { public static readonly Table It = new(); }

    public sealed record Quote : Block { public static readonly Quote It = new(); }

    public sealed record Callout(string Kind) : Block;
}

public abstract record Bullet
{
    private Bullet() { }

    public sealed record Dot(int Level) : Bullet;

    public sealed record Number(string Text) : Bullet;

    public sealed record Task(bool IsDone) : Bullet;
}

/// <summary>表格的一格，位置从行首算起。</summary>
/// <param name="Runs">这一格里每段字的样子，位置从这一格算起。自己折行画的时候照这一份。</param>
/// <param name="Left">这一格的左边，从表格的左边算起。</param>
public sealed record Cell(Span Range, CellAlign Align, string Words, Values<Dressed> Runs, double Left = 0, double Width = 0)
{
    /// <summary>夹着的公式，位置从这一格算起。</summary>
    public Values<Sum> Maths { get; init; }
}

/// <summary>整段的一张图。高是 0 的取不到，不占地方。</summary>
/// <param name="IsLater">附件还没取到这台设备上：不是没有了，点一下就取。</param>
/// <param name="Percent">正取着的，取到了百分之几。没在取是空的。</param>
public sealed record Picture(
    string Target, string Label = "", double Width = 0, double Height = 0, bool IsInk = false, bool IsLater = false, int? Percent = null,
    bool IsRemoteBlocked = false, string RemoteHost = "", int? RequestedWidth = null);

/// <summary>一行怎么画。生成以后不再变，两份一样的才真的相等。</summary>
public sealed record LineLook
{
    public PaintKind Kind { get; init; } = PaintKind.Body.It;
    public Block? Block { get; init; }
    public int Quote { get; init; }

    /// <summary>正文从纸的左边缩进多少。</summary>
    public double Indent { get; init; }

    /// <summary>这一片的底色从哪里开始，比正文靠左。</summary>
    public double Edge { get; init; }

    /// <summary>一行多高，基线离顶上多远。</summary>
    public double Height { get; init; }
    public double Baseline { get; init; }

    /// <summary>整行都是这个样子，<see cref="Runs"/> 里的除外。</summary>
    public TextLook Text { get; init; }
    public Values<Dressed> Runs { get; init; }
    public Values<Wash> Washes { get; init; }
    public Values<Dots> Dots { get; init; }
    public Values<Lead> Leads { get; init; }
    public Values<Sum> Maths { get; init; }
    public Bullet? Bullet { get; init; }

    /// <summary>整行的原文都收着，只看得到画出来的东西。</summary>
    public bool IsFolded { get; init; }
    public double Above { get; init; }
    public double Below { get; init; }

    /// <summary>一片底色的上下内边距，头一行、末一行才用上。</summary>
    public double Pad { get; init; }
    public Picture? Picture { get; init; }

    /// <summary>画出来的公式、图表。</summary>
    public Figure? Figure { get; init; }
    public Values<Cell> Cells { get; init; }

    /// <summary>格子放不下，字由我们自己折行画。</summary>
    public bool IsWrapped { get; init; }

    /// <summary>是不是这一片的头一行、末一行。</summary>
    public bool IsFirst { get; init; } = true;
    public bool IsLast { get; init; } = true;

    /// <summary>大标题印在一条通栏的色带上。</summary>
    public bool IsBand { get; init; }
    public bool IsCentered { get; init; }

    public double SpaceAbove => Above + (IsFirst ? Pad : 0);
    public double SpaceBelow => Below + (IsLast ? Pad : 0);
}

/// <summary>提示块的几种。</summary>
public sealed record CalloutLook(string Name, Glyph Glyph, Use Ink, Use Ground)
{
    private static readonly CalloutLook Tip = new("提示", Glyph.Tip, Use.Ok, Use.Sunk);
    private static readonly CalloutLook Important = new("重要", Glyph.Important, Use.Accent, Use.Wash);
    private static readonly CalloutLook Warning = new("注意", Glyph.Warning, Use.Need, Use.NeedWash);
    private static readonly CalloutLook Caution = new("小心", Glyph.Trouble, Use.Bad, Use.NeedWash);
    private static readonly CalloutLook Note = new("说明", Glyph.Note, Use.WashInk, Use.Wash);

    public static CalloutLook Of(string kind) => kind switch
    {
        "tip" => Tip,
        "important" => Important,
        "warning" => Warning,
        "caution" => Caution,
        _ => Note,
    };
}
