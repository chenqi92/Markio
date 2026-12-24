using System.Runtime.InteropServices;
using Markio.Design;

namespace Markio.Formulas;

/// <summary>夹在公式里的几个字，用正文的字体。</summary>
/// <param name="X">左边，从公式的左边算起。</param>
/// <param name="Y">基线，往下是正的，从公式自己的基线算起。</param>
public readonly record struct MathWords(string Text, MathVoice Voice, double Size, double X, double Y);

/// <summary>排好的一个公式：一整条路径，加上夹着的几个字。横着从左边算起，竖着从基线算起、往下是正的。</summary>
public sealed record MathPicture(double Width, double Ascent, double Descent, Outline Shape, IReadOnlyList<MathWords> Words)
{
    public double Height => Ascent + Descent;
}

/// <summary>排好的一块：多宽，基线上下各多高，里面有什么。位置从基线左端算起，往上是正的。</summary>
internal sealed class MathBox
{
    private abstract record Ink(double X, double Y);

    private sealed record Drawn(double X, double Y, Outline Shape, double Scale) : Ink(X, Y);

    private sealed record Said(double X, double Y, string Text, MathVoice Voice, double Size) : Ink(X, Y);

    private readonly List<Ink> inks = [];

    public double Width { get; set; }
    public double Ascent { get; set; }
    public double Descent { get; set; }

    /// <summary>斜体字右上角探出去多少，上标要让开。</summary>
    public double Italic { get; set; }

    /// <summary>帽子对着哪里。</summary>
    public double? Peak { get; set; }

    /// <summary>只有一个字，上下标贴着它放；是哪一个字。</summary>
    public int? Glyph { get; set; }

    public double Height => Ascent + Descent;

    public void Add(MathBox box, double x, double y = 0)
    {
        foreach (var ink in box.inks) inks.Add(ink with { X = ink.X + x, Y = ink.Y + y });
        (Ascent, Descent) = (Math.Max(Ascent, box.Ascent + y), Math.Max(Descent, box.Descent - y));
    }

    public void Draw(Outline shape, double scale, double x = 0, double y = 0) => inks.Add(new Drawn(x, y, shape, scale));

    public void Say(string text, MathVoice voice, double size) => inks.Add(new Said(0, 0, text, voice, size));

    /// <summary>一条横线，左下角在这里。</summary>
    public void Rule(double x, double y, double width, double height)
    {
        Draw(Loop((0, 0), (0, height), (width, height), (width, 0)), 1, x, y);
        (Ascent, Descent) = (Math.Max(Ascent, y + height), Math.Max(Descent, -y));
    }

    /// <summary>绕着这一块画个框。</summary>
    public void Frame(double thick)
    {
        var (low, high) = (-Descent, Ascent);
        var outside = Loop((0, low), (0, high), (Width, high), (Width, low));
        // 里面那一圈反着转，中间才是空的。
        var inside = Loop((thick, low + thick), (Width - thick, low + thick), (Width - thick, high - thick), (thick, high - thick));
        Draw(new Outline([.. outside.Steps, .. inside.Steps]), 1);
    }

    /// <summary>一顶尖帽子，左下角在这里。</summary>
    public void Peaked(double x, double y, double width, double height, double thick) =>
        Draw(Loop((0, 0), (width / 2, height), (width, 0), (width - thick * 1.1, 0), (width / 2, height - thick), (thick * 1.1, 0)), 1, x, y);

    /// <summary>从左下角到右上角划一道。</summary>
    public void Cross(double thick)
    {
        var (dx, dy) = (Width, Height);
        var length = Math.Max(1e-6, Math.Sqrt(dx * dx + dy * dy));
        var (x, y) = (dy / length * thick / 2, dx / length * thick / 2);
        Draw(Loop((-x, -Descent + y), (Width - x, Ascent + y), (Width + x, Ascent - y), (x, -Descent - y)), 1);
    }

    /// <summary>和字体里的字转的方向一样，叠在一起才不会挖出洞来。</summary>
    private static Outline Loop(params ReadOnlySpan<(double X, double Y)> dots)
    {
        var steps = new List<Outline.Step>();
        foreach (var (x, y) in dots) steps.Add(new Outline.Step(steps.Count == 0 ? Outline.Kind.Move : Outline.Kind.Line, new Outline.Dot(x, y)));
        steps.Add(new Outline.Step(Outline.Kind.Close, steps[0].One));
        return new Outline(steps);
    }

    public void Clear() => inks.Clear();

    /// <summary>从左到右接起来。</summary>
    public static MathBox Row(List<MathBox> boxes)
    {
        if (boxes is [var only]) return only;
        var whole = new MathBox();
        foreach (var box in boxes)
        {
            whole.Add(box, whole.Width);
            whole.Width += box.Width;
        }
        return whole;
    }

    public MathPicture Picture()
    {
        var (steps, words) = (new List<Outline.Step>(), new List<MathWords>());
        foreach (var ink in inks)
        {
            if (ink is Said said)
            {
                words.Add(new MathWords(said.Text, said.Voice, said.Size, said.X, -said.Y));
                continue;
            }
            var drawn = (Drawn)ink;
            Outline.Dot At(Outline.Dot dot) => new(drawn.X + dot.X * drawn.Scale, -(drawn.Y + dot.Y * drawn.Scale));
            foreach (var step in drawn.Shape.Steps) steps.Add(new Outline.Step(step.Kind, At(step.One), At(step.Two), At(step.Three)));
        }
        return new MathPicture(Width, Ascent, Descent, new Outline(steps), words);
    }
}
