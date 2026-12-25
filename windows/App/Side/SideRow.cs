using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Markio.Ui.Side;

/// <summary>侧栏里几种看法共用的一行。</summary>
internal static class SideRow
{
    public const double High = 28, Size = 13.5, Step = 16;

    /// <summary>外面一圈留白，里面是垫着底色的一条。</summary>
    /// <param name="mark">名字前面的，占 18。</param>
    public static Grid Of(FrameworkElement? mark, FrameworkElement name, int depth = 0, bool isOn = false, UIElement? end = null, FrameworkElement? arrow = null)
    {
        var line = Make.Line("14,18,*,Auto", 5, arrow, mark, name, end);
        line.Padding = new Thickness(4 + depth * Step, 0, 8, 0);
        var ground = new Border { Child = line, CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 7)), Margin = new Thickness(8, 0.5, 8, 0.5) };
        if (isOn) ground.Background = Worn.Brush(Use.SideWash);
        return new Grid { Children = { ground }, Background = Worn.Brush(Tone.White.Faded(0)) };
    }

    public static TextBlock Name(string name, bool isOn = false, bool isStrong = false) => Make.Words(name, Voice.Ui, Size, isStrong ? 600 : 400, isOn ? Use.SideWashInk : Use.SideInk);

    public static FrameworkElement Mark(Glyph glyph, bool isOn = false) => Make.Icon(glyph, 17, isOn ? Use.SideWashInk : Use.SideInk2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center);

    /// <summary>展开、收着的小三角。</summary>
    public static FrameworkElement Arrow(bool isOpen, Use use = Use.SideInk2, double size = 15)
    {
        var arrow = Make.Icon(Glyph.Next, size, use);
        (arrow.RenderTransformOrigin, arrow.RenderTransform, arrow.HorizontalAlignment) = (new Windows.Foundation.Point(0.5, 0.5), new RotateTransform { Angle = isOpen ? 90 : 0 }, HorizontalAlignment.Center);
        return arrow;
    }

    /// <summary>一个文件用什么图标。</summary>
    public static Glyph GlyphOf(FileKind kind) => kind switch { FileKind.Folder => Glyph.Folder, FileKind.Doc => Glyph.Doc, FileKind.Text => Glyph.Code, FileKind.Picture => Glyph.Image, _ => Glyph.Share };

    /// <summary>指上去垫一层淡淡的颜色，0.12 秒过渡。</summary>
    public static T Hovers<T>(this T row) where T : Grid
    {
        var shade = new Border { Background = Worn.Brush(Use.SideInk), Opacity = 0, CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 7)), Margin = new Thickness(8, 0.5, 8, 0.5), IsHitTestVisible = false };
        row.Children.Add(shade);
        row.PointerEntered += (_, _) => Motion.ToOpacity(shade, 0.05, Motion.HoverMs);
        row.PointerExited += (_, _) => Motion.ToOpacity(shade, 0, Motion.HoverMs);
        return row;
    }

    /// <summary>读屏听的：叫什么，是不是选中了、展开着。</summary>
    public static T Told<T>(this T row, string name, string status = "") where T : FrameworkElement
    {
        AutomationProperties.SetItemStatus(row, status);
        return row.Named(name);
    }

    /// <summary>侧栏里的小按钮，开着的垫一层底色。</summary>
    public static Flat Switch(Glyph glyph, string name, bool isOn, Action act, double width = 26, double size = 15) => Lit(Make.Icon(glyph, size, isOn ? Use.SideWashInk : Use.SideInk2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center), name, isOn, act, width);

    public static Flat Lit(UIElement face, string name, bool isOn, Action act, double width = 26, Use wash = Use.SideWash)
    {
        var button = new Flat(face, name, act, hasTip: true) { Width = width, Height = 24, CornerRadius = new CornerRadius(5), AllowFocusOnInteraction = false };
        if (isOn) button.Background = Worn.Brush(wash);
        AutomationProperties.SetItemStatus(button, isOn ? "开着" : "");
        return button;
    }
}
