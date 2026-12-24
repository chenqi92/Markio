using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>没做成的事、做好了还能撤的事，在底下说一句，过一会儿自己收起来。</summary>
internal sealed partial class Toast : ContentControl
{
    /// <param name="act">能接着做的一件，空的就是没做成，前面画出错的记号。</param>
    public Toast(string text, string? act = null, Action? run = null, bool isGood = false)
    {
        var words = Make.Words(text, Voice.Ui, 14, 500, Use.Ink, 1.45, lines: 4);
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Assertive);
        Content = new Border
        {
            Child = Make.Line("Auto,*,Auto", 10, act is null && !isGood ? Make.Icon(Glyph.Trouble, 19, Use.Need) : Make.Icon(Glyph.Check, 19, Use.Ok), words, act is null ? null : Side.SearchPane.Small(act, run ?? (() => { }))), Background = Worn.Brush(Use.Raised), BorderBrush = Worn.Brush(Use.Line), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 12)), Padding = new Thickness(16, 12, 18, 12), MaxWidth = 560,
        };
        (HorizontalAlignment, VerticalAlignment, Margin, IsTabStop) = (HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(20, 0, 20, 28), false);
    }
}
