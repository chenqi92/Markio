using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Markio.Ui.Code;

/// <summary>源码那一面的版面：等宽的字，每一行一样高。</summary>
internal sealed record CodeStyle(Look Look, double Scale, bool IsWrapped, bool ShowsBlanks)
{
    public double Size { get; } = Math.Round(Look.Skin.Type.Size * 0.82 * Scale * 2) / 2;
    public double High => Math.Round(Size * 1.65);
    public FontFamily Face => Worn.Family(Voice.Mono);

    /// <summary>一段一样颜色的字。行距照这里的，换了备用字体也不会高低不齐。</summary>
    public TextBlock Words(string text = "") => new()
    {
        Text = text, FontFamily = Face, FontSize = Size, LineHeight = High, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextWrapping = TextWrapping.NoWrap, UseLayoutRounding = false, IsTextScaleFactorEnabled = false,
        Foreground = Worn.Brush(Use.Ink), Language = "zh-CN", TextLineBounds = TextLineBounds.Full, IsHitTestVisible = false,
    };
}

/// <summary>用系统的排版量字。</summary>
internal sealed class CodeRuler : ICodeRuler
{
    private readonly CodeStyle style;

    public double Cell { get; }

    public CodeRuler(CodeStyle style)
    {
        this.style = style;
        // 量得长一点再除，小数点后面几位才准：一行两百个字，错一点点光标就偏了。
        Cell = Measure(new string('0', 200)) / 200;
    }

    public double Width(string letter)
    {
        // 单独一个附标量出来不准，跟在一个字后面量。
        var many = letter.Length == 1 ? Measure("0" + string.Concat(Enumerable.Repeat(letter, 20)) + "0") - Cell * 2 : (Measure($"0{letter}0") - Cell * 2) * 20;
        return Math.Max(0, many / 20);
    }

    private double Measure(string words)
    {
        var block = style.Words(words);
        block.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return block.DesiredSize.Width;
    }
}
