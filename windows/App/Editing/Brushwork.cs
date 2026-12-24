using Markio.Design;
using Markio.Formulas;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Markio.Ui.Editing;

/// <summary>往一层上画简单的形状。每画一遍都从头来。</summary>
internal sealed class Brushwork(Canvas canvas)
{
    public void Clear() => canvas.Children.Clear();

    public T Put<T>(T element, double x, double y) where T : UIElement
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        canvas.Children.Add(element);
        return element;
    }

    public void Fill(double left, double top, double right, double bottom, Tone tone) => Slab(left, top, right, bottom, tone, default);

    public void Slab(double left, double top, double right, double bottom, Tone tone, CornerRadius corner)
    {
        if (right <= left || bottom <= top) return;
        Put(new Border { Width = right - left, Height = bottom - top, Background = Worn.Brush(tone), CornerRadius = corner, IsHitTestVisible = false }, left, top);
    }

    public void Dot(double x, double y, double radius, Tone tone) =>
        Put(new Ellipse { Width = radius * 2, Height = radius * 2, Fill = Worn.Brush(tone), IsHitTestVisible = false }, x - radius, y - radius);

    public void Ring(double x, double y, double radius, double width, Tone tone) =>
        Put(new Ellipse { Width = radius * 2 + width, Height = radius * 2 + width, Stroke = Worn.Brush(tone), StrokeThickness = width, IsHitTestVisible = false }, x - radius - width / 2, y - radius - width / 2);

    public void Icon(Glyph glyph, double x, double y, double size, Tone tone) =>
        Put(new Path { Data = Shapes.Icon(glyph, size), Fill = Worn.Brush(tone), IsHitTestVisible = false }, x, y);

    /// <summary>一个排好的公式，左端的基线在这里。整个是一条路径，夹着的汉字另外摆。</summary>
    public Canvas Formula(MathPicture picture, double left, double baseline, double scale, Tone ink, Maths maths)
    {
        // 屏幕阅读器念外面这一层的名字就够了。
        var whole = new Canvas { Width = picture.Width * scale, Height = picture.Height * scale, IsHitTestVisible = false };
        var rise = picture.Ascent * scale;
        whole.Children.Add(new Path { Data = Shapes.Geometry(picture.Shape, scale, 0, rise), Fill = Worn.Brush(ink), IsHitTestVisible = false });
        foreach (var words in picture.Words)
        {
            var look = maths.Look(words.Voice, words.Size * scale, ink);
            var block = Ruler.Words(words.Text, [new Dressed(new Markio.Text.Span(0, words.Text.Length), look)]);
            AutomationProperties.SetAccessibilityView(block, AccessibilityView.Raw);
            new Brushwork(whole).Words(block, words.X * scale, rise + words.Y * scale);
        }
        return Put(whole, left, baseline - rise);
    }

    /// <summary>一行字，基线落在 <paramref name="baseline"/> 上。</summary>
    /// <param name="right">给了就靠右，字的右边在这里。</param>
    public TextBlock Words(TextBlock words, double left, double baseline, double? right = null)
    {
        (words.UseLayoutRounding, words.IsHitTestVisible, words.IsTextScaleFactorEnabled, words.LineHeight) = (false, false, false, 0);
        words.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Put(words, right is { } edge ? edge - words.DesiredSize.Width : left, baseline - words.BaselineOffset);
    }
}
