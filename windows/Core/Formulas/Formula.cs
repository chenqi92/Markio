using Markio.Text;

namespace Markio.Formulas;

/// <summary>一个 TeX 公式。看不懂的写法整个不认，界面就照原文放着。</summary>
/// <param name="Tag">写在最右边的编号。</param>
public sealed record Formula(MathNode Root, string? Tag)
{
    /// <summary>认不出来就是空的。</summary>
    public static Formula? Of(string source)
    {
        if (source.Length > MathParser.Most || string.IsNullOrWhiteSpace(source)) return null;
        var parser = new MathParser(source);
        try
        {
            var rows = parser.Rows("");
            return new Formula(rows is [[var only]] ? only : new MathNode.Grid(Of(rows), [MathSide.End, MathSide.Start], IsTight: false, IsDisplay: true), parser.Tag);
        }
        catch (MathParser.Unknown)
        {
            return null;
        }
    }

    internal static Values<Values<MathNode>> Of(IEnumerable<List<MathNode>> rows) => [.. rows.Select(row => (Values<MathNode>)[.. row])];
}

/// <summary>两样东西挨着时空多少，由它们各是什么定。</summary>
public enum MathRole : byte { Ordinary, Large, Binary, Relation, Opening, Closing, Punctuation, Inner }

public enum MathStyle : byte { Display, Text, Script, Tiny }

public enum MathSide : byte { Start, Center, End }

public enum MathVoice : byte { Plain, Bold, Italic, Sans, Mono }

/// <summary>公式的语法树。字母已经换成数学字母区里的，照着画就好。</summary>
public abstract record MathNode
{
    private MathNode() { }

    public static readonly MathNode Empty = new Row([]);

    public sealed record Row(Values<MathNode> Nodes) : MathNode;

    public sealed record Sign(string Text, MathRole Role) : MathNode;

    /// <summary>sin、lim 这些。</summary>
    public sealed record Name(string Text, bool HasLimits) : MathNode;

    public sealed record Words(string Text, MathVoice Voice) : MathNode;

    /// <summary>按字号算。</summary>
    public sealed record Space(double Width) : MathNode;

    public sealed record Fraction(MathNode Top, MathNode Bottom, bool HasLine, MathStyle? Style) : MathNode;

    public sealed record Root(MathNode Inside, MathNode? Index) : MathNode;

    /// <param name="IsLimits">写在正上正下，行里的公式除外。</param>
    public sealed record Scripts(MathNode Base, MathNode? Below, MathNode? Above, bool IsLimits) : MathNode;

    /// <summary>跟着里面长高的括号，中间也可以有几根。</summary>
    public sealed record Fenced(Values<MathNode> Parts, string Left, Values<string> Middles, string Right) : MathNode;

    public sealed record Sized(string Text, double Height, MathRole Role) : MathNode;

    public sealed record Accent(MathNode Base, string Mark, bool IsWide, bool IsBelow) : MathNode;

    public sealed record Arrow(string Mark, MathNode Above, MathNode? Below) : MathNode;

    public sealed record Grid(Values<Values<MathNode>> Rows, Values<MathSide> Sides, bool IsTight, bool IsDisplay) : MathNode;

    public sealed record Styled(MathStyle Style, MathNode Inside) : MathNode;

    public sealed record Roled(MathNode Inside, MathRole Role) : MathNode;

    public sealed record Phantom(MathNode Inside) : MathNode;

    public sealed record Boxed(MathNode Inside) : MathNode;

    public sealed record Cancelled(MathNode Inside) : MathNode;
}
