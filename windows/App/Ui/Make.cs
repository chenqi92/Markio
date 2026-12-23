using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.Text;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Markio.Ui;

/// <summary>搭界面用的小零件。</summary>
internal static class Make
{
    public static TextBlock Words(string text, Voice voice, double size, int weight = 400, Use use = Use.Ink, double leading = 0, int lines = 1, Skin? skin = null) => new()
    {
        Text = text, FontFamily = Worn.Family(voice, skin), FontSize = size, FontWeight = new FontWeight((ushort)weight), Foreground = Worn.Brush(use),
        TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = lines == 1 ? TextWrapping.NoWrap : TextWrapping.Wrap, MaxLines = lines,
        LineHeight = leading > 0 ? Math.Round(size * leading) : 0, LineStackingStrategy = leading > 0 ? LineStackingStrategy.BlockLineHeight : LineStackingStrategy.MaxHeight,
        VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Full,
    };

    /// <summary>篇数、时间这些数字，宽窄一样，上下对得齐。</summary>
    public static TextBlock Digits(string text, double size, Use use = Use.Ink3)
    {
        var words = Words(text, Worn.Skin.Slot.Digits == "mono" ? Voice.Mono : Voice.Ui, size, use: use);
        Typography.SetNumeralAlignment(words, FontNumeralAlignment.Tabular);
        return words;
    }

    /// <summary>小节的标题：最近、需要你。</summary>
    public static TextBlock Section(string text)
    {
        var words = Words(text, Voice.Heading, 18, Worn.Skin.Type.HeadingWeight, Use.Heading);
        AutomationProperties.SetHeadingLevel(words, AutomationHeadingLevel.Level2);
        return words;
    }

    public static Path Icon(Glyph glyph, double size, Use use = Use.Ink2) => Icon(glyph, size, Worn.Look[use]);

    public static Path Icon(Glyph glyph, double size, Tone tone)
    {
        var icon = new Path { Data = Shapes.Icon(glyph, size), Fill = Worn.Brush(tone), Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        // 名字写在旁边，或者写在按钮上，图标自己不用念。
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return icon;
    }

    /// <summary>行和行之间的线，粗细颜色跟着主题。</summary>
    public static Rectangle Hairline(Use use = Use.Line, Thickness margin = default) =>
        new() { Height = Worn.Skin.Line, Fill = Worn.Brush(use), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = margin };

    public static Rectangle Upright(Use use) => new() { Width = Worn.Skin.Line, Fill = Worn.Brush(use), VerticalAlignment = VerticalAlignment.Stretch };

    public static StackPanel Column(double gap, params UIElement?[] all) => Fill(new StackPanel { Spacing = gap }, all);

    public static StackPanel Row(double gap, params UIElement?[] all) => Fill(new StackPanel { Spacing = gap, Orientation = Orientation.Horizontal }, all);

    private static StackPanel Fill(StackPanel panel, UIElement?[] all)
    {
        foreach (var one in all) if (one is not null) panel.Children.Add(one);
        return panel;
    }

    /// <summary>几样东西排成一行，宽度各是 <paramref name="widths"/>，写法和 XAML 里一样：<c>*</c>、<c>Auto</c>、数字。</summary>
    public static Grid Line(string widths, double gap, params UIElement?[] all)
    {
        var grid = new Grid { ColumnSpacing = gap };
        foreach (var width in widths.Split(','))
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(width) });
        }
        for (var at = 0; at < all.Length; at++)
        {
            if (all[at] is not { } one) continue;
            Grid.SetColumn((FrameworkElement)one, at);
            grid.Children.Add(one);
        }
        return grid;
    }

    private static GridLength Length(string text) => text switch
    {
        "Auto" => GridLength.Auto,
        ['.' or (>= '0' and <= '9'), ..] when !text.EndsWith('*') => new GridLength(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture)),
        "*" => new GridLength(1, GridUnitType.Star),
        _ => new GridLength(double.Parse(text[..^1], System.Globalization.CultureInfo.InvariantCulture), GridUnitType.Star),
    };

    public static T Named<T>(this T element, string name) where T : DependencyObject
    {
        AutomationProperties.SetName(element, name);
        return element;
    }

    public static T With<T>(this T element, Action<T> change)
    {
        change(element);
        return element;
    }

    /// <summary>什么都没有的时候。</summary>
    public static UIElement Empty(Glyph glyph, string text)
    {
        var column = Column(12, Icon(glyph, 40, Use.Ink3).With(it => it.HorizontalAlignment = HorizontalAlignment.Center), Words(text, Voice.Ui, 16, 500, Use.Ink2, lines: 2));
        (column.HorizontalAlignment, column.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        return column;
    }
}
