using System.Diagnostics;
using Markio.Design;
using Markio.Formulas;
using Xunit;

namespace Markio.Tests.Formulas;

public class MathLayoutTests
{
    private const double Size = 20;

    private static MathPicture Laid(string source, bool isDisplay = true) => new MathLayout(Size, (text, _, size) => text.Length * size).Picture(Formula.Of(source)!, isDisplay);

    private static (double Left, double Top, double Right, double Bottom) Around(Outline shape)
    {
        var dots = shape.Steps.Where(it => it.Kind != Outline.Kind.Close).Select(it => it.End).ToList();
        return (dots.Min(it => it.X), dots.Min(it => it.Y), dots.Max(it => it.X), dots.Max(it => it.Y));
    }

    [Fact]
    public void 字体解得开()
    {
        var font = MathFont.Own;
        Assert.Equal(1000, font.Em);
        // 常用的字都有形状，量出来的边框和形状对得上。
        foreach (var letter in (string[])["x", "2", "∑", "√", "𝑥", "∞", "(", "ℝ"])
        {
            var glyph = font.Glyph(System.Text.Rune.GetRuneAt(letter, 0).Value);
            Assert.NotNull(glyph);
            var (left, bottom, right, top) = font.Box(glyph.Value);
            var dots = font.Shape(glyph.Value).Steps.Where(it => it.Kind != Outline.Kind.Close).Select(it => it.End).ToList();
            Assert.InRange(dots.Min(it => it.X), left - 1, right);
            Assert.InRange(dots.Max(it => it.Y), top - 60, top + 1);
            Assert.True(font.Advance(glyph.Value) > 0 && right > left && top > bottom, letter);
        }
        // 分数线在小写字母腰上那么高，细细一条。
        Assert.InRange(font[MathFont.Constant.AxisHeight], 200, 300);
        Assert.InRange(font[MathFont.Constant.FractionRuleThickness], 40, 90);
        Assert.InRange(font.ScriptScale, 0.6, 0.8);
        Assert.NotEmpty(font.Parts(font.Glyph('(')!.Value, isTall: true));
    }

    [Fact]
    public void 常见的都排得出来_不出自己的框()
    {
        foreach (var source in FormulaTests.Samples)
        {
            foreach (var isDisplay in (bool[])[true, false])
            {
                var picture = Laid(source, isDisplay);
                Assert.True(picture.Width > 0 && picture.Height > 0, source);
                var (left, top, right, bottom) = Around(picture.Shape);
                Assert.True(left > -Size * 0.5 && right < picture.Width + Size * 0.5 && top > -picture.Ascent - 1 && bottom < picture.Descent + 1, $"{source}: {left} {top} {right} {bottom}，框是 {picture.Width} {picture.Ascent} {picture.Descent}");
                Assert.All(picture.Words, it => Assert.InRange(it.X, 0, picture.Width));
            }
        }
    }

    [Fact]
    public void 上下标分数根号各在各的位置()
    {
        var plain = Laid("x");
        var power = Laid("x^2");
        Assert.True(power.Ascent > plain.Ascent + 2 && power.Width > plain.Width && power.Descent == plain.Descent);
        Assert.True(Laid("x_2").Descent > plain.Descent + 2);
        // 单独一行的分数比夹在字里的高。
        Assert.True(Laid("\\frac{a}{b}").Height > Laid("\\frac{a}{b}", isDisplay: false).Height * 1.15);
        // 单独一行的求和，上下限写在正上正下；夹在字里的写在旁边。
        Assert.True(Laid("\\sum_{i=1}^{n}").Height > Laid("\\sum_{i=1}^{n}", isDisplay: false).Height * 1.5);
        Assert.True(Laid("\\sqrt{x}").Width > plain.Width * 1.5);
        // 帽子都画得出来，盖在字上面；宽的跟着内容变宽。
        foreach (var hat in (string[])["hat", "check", "breve", "acute", "grave", "tilde", "bar", "vec", "dot", "ddot", "mathring"])
        {
            var worn = Laid($"\\{hat}{{x}}");
            Assert.True(worn.Ascent > plain.Ascent + 1 && worn.Shape.Steps.Count > plain.Shape.Steps.Count && worn.Width == plain.Width, hat);
        }
        Assert.True(Laid("\\widehat{abc}").Shape.Steps.Count > Laid("abc").Shape.Steps.Count);
        // 括号跟着里面长高。
        Assert.True(Laid("\\left( \\frac{\\frac{a}{b}}{\\frac{c}{d}} \\right)").Height > Laid("(a)").Height * 2.5);
        // 减号两边空开，负号不空。
        Assert.True(Laid("a-b").Width > Laid("a").Width + Laid("-b").Width + 2);
        // 站住的地方留着，字不画。
        var ghost = Laid("\\phantom{x}");
        Assert.Equal(plain.Width, ghost.Width, 6);
        Assert.Empty(ghost.Shape.Steps);
        Assert.Equal("室", Assert.Single(Laid("T_{\\text{室}}").Words).Text);
    }

    [Fact]
    public void 再高的括号也拼得出来()
    {
        var rows = string.Join(" \\\\ ", Enumerable.Repeat("a & b", 30));
        var tall = Laid($"\\begin{{pmatrix}} {rows} \\end{{pmatrix}}");
        var (_, top, _, bottom) = Around(tall.Shape);
        Assert.True(tall.Height > Size * 30);
        Assert.True(bottom - top > tall.Height * 0.88);
    }

    /// <summary>打字的时候一个字排一遍，要感觉不到。</summary>
    [Fact]
    public void 排一个公式很快()
    {
        foreach (var source in FormulaTests.Samples) Laid(source);
        var watch = Stopwatch.StartNew();
        for (var time = 0; time < 5; time++) foreach (var source in FormulaTests.Samples) Laid(source);
        var each = watch.Elapsed.TotalMilliseconds / (5 * FormulaTests.Samples.Length);
        Assert.True(each < 5, $"一个 {each:0.00} 毫秒");
    }
}
