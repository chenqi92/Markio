using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Editing;

/// <summary>排版的一小块板：标题一行，字一行，段落一行。不用记快捷键，指上去也会告诉你。</summary>
internal static class FormatFlyout
{
    public static Flyout Of(Editor? editor, Action back, Action pickImage)
    {
        var flyout = new Flyout { AreOpenCloseAnimationsEnabled = false };
        void Then(Action act)
        {
            flyout.Hide();
            act();
            back();
        }
        Flat Button(FormatItem item, UIElement face, double width)
        {
            var button = new Flat(face, item.Name, () => Then(() => editor?.Press(item.Does))) { Width = width, Height = 38, AllowFocusOnInteraction = false };
            ToolTipService.SetToolTip(button, $"{item.Name}（{item.Keys}）");
            return button;
        }
        var headings = Make.Row(4, [.. FormatItem.Headings.Select((item, at) => Button(item, Middle(Make.Words(item.Name, at == 0 ? Voice.Text : Voice.Heading, at switch { 0 => 14, 1 => 18, 2 => 16, _ => 14 },
            at == 0 ? 400 : Math.Max(600, Worn.Skin.Type.HeadingWeight), at == 0 ? Use.Ink : Use.Heading)), 71))]);
        var marks = Make.Row(4, [.. FormatItem.Marks.Select(it => Button(it, Middle(Make.Icon(it.Glyph, 20)), 46))]);
        Flat Own(Glyph glyph, string name, Action act) => new(Middle(Make.Icon(glyph, 20)), name, () => Then(act), hasTip: true) { Width = 46, Height = 38, AllowFocusOnInteraction = false };
        var blocks = Make.Row(4, [.. FormatItem.Blocks.Select(it => Button(it, Middle(Make.Icon(it.Glyph, 20)), 46)), Own(Glyph.Table, "表格", () => editor?.Press(FormatItem.Table)), Own(Glyph.Image, "图片", pickImage)]);
        flyout.Content = Make.Column(4, headings, Make.Hairline(margin: new Thickness(4)), marks, blocks);
        flyout.FlyoutPresenterStyle = Panel(new Thickness(8), 320);
        return flyout;
    }

    private static T Middle<T>(T face) where T : FrameworkElement => face.With(it => (it.HorizontalAlignment, it.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center));

    /// <summary>浮出来的一块板，边和角跟着主题。</summary>
    public static Style Panel(Thickness padding, double width) => new(typeof(FlyoutPresenter))
    {
        Setters =
        {
            new Setter(Control.PaddingProperty, padding), new Setter(FrameworkElement.MaxWidthProperty, width), new Setter(FrameworkElement.MinWidthProperty, 0.0),
            new Setter(Control.BackgroundProperty, Worn.Brush(Use.Raised)), new Setter(Control.BorderBrushProperty, Worn.Brush(Use.Line)), new Setter(Control.CornerRadiusProperty, new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 12))),
        },
    };
}
