using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.Text;

namespace Markio.Ui;

/// <summary>按主次四阶拉开体量的按钮：主行动钮高一档实色突出，次动作矮一档细框，行内用小胶囊，退让动作用无框轻字。</summary>
internal static class Press
{
    /// <param name="isMain">最该点的那一个（34px 实色主钮，其余为 28px 次级细框钮）。</param>
    public static Button Of(string name, Action act, bool isMain = false, bool isEnabled = true)
    {
        var button = new Button
        {
            Content = name,
            FontSize = isMain ? 14 : 12.5,
            FontWeight = new FontWeight((ushort)(isMain ? 620 : 500)),
            Padding = isMain ? new Thickness(16, 6, 16, 7) : new Thickness(11, 4, 11, 5),
            MinHeight = isMain ? 34 : 28,
            MinWidth = 0,
            CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius + (isMain ? 1 : 0), isMain ? 9 : 7)),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = isEnabled,
        };
        if (isMain) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Runs(act);
        return button;
    }

    /// <summary>行内、卡片内的小胶囊钮（25px），比常规按钮更轻巧。</summary>
    public static Flat Chip(string name, Action act, bool isEnabled = true)
    {
        var label = Make.Words(name, Voice.Ui, 12, 540, Use.Ink2);
        var wrap = new Border
        {
            Child = label,
            Padding = new Thickness(9.5, 3, 9.5, 3.5),
            MinHeight = 25,
            CornerRadius = new CornerRadius(999),
            Background = Worn.Brush(Use.Sunk),
            BorderBrush = Worn.Brush(Use.Line),
            BorderThickness = new Thickness(1),
        };
        return new Flat(wrap, name, act)
        {
            CornerRadius = new CornerRadius(999),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = isEnabled,
        };
    }

    /// <summary>退让型无框轻字钮（25px）：取消、重来、否定动作平时不画方框。</summary>
    public static Flat Quiet(string name, Action act, bool isRisk = false, bool isEnabled = true)
    {
        var label = Make.Words(name, Voice.Ui, 12, 500, isRisk ? Use.Bad : Use.Ink2);
        var wrap = new Border { Child = label, Padding = new Thickness(7.5, 3, 7.5, 3.5), MinHeight = 25 };
        return new Flat(wrap, name, act)
        {
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = isEnabled,
        };
    }

    /// <summary>顶栏与侧栏底部的醒目主创作胶囊（图标 + 短字），与旁边的次级小图标拉开大小错落。</summary>
    public static Flat Pill(Glyph glyph, string label, string tip, Action act, bool isSide = false)
    {
        var fg = isSide ? Use.SideWashInk : Use.OnAccent;
        var bg = isSide ? Use.SideWash : Use.Accent;
        var row = Make.Line("Auto,Auto", 4.5, Make.Icon(glyph, 13.5, fg), Make.Words(label, Voice.Ui, 12.5, 620, fg));
        var box = new Border
        {
            Child = row,
            Padding = new Thickness(10.5, 0, 11.5, 0),
            Height = isSide ? 27 : 29,
            CornerRadius = new CornerRadius(999),
            Background = Worn.Brush(bg),
        };
        return new Flat(box, tip, act, hasTip: true)
        {
            CornerRadius = new CornerRadius(999),
            VerticalAlignment = VerticalAlignment.Center,
            AllowFocusOnInteraction = false,
        };
    }
}
