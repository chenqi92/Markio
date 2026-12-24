using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui.Editing;

/// <summary>正文底下那一句：改了标题，还有链接指着旧名字。不挡着写，点了才改。</summary>
internal sealed partial class OfferLine : Grid
{
    private readonly Editor editor;
    private readonly Hands hands;
    private TitleOffer? shown;

    public OfferLine(Editor editor, Hands hands)
    {
        (this.editor, this.hands, Visibility) = (editor, hands, Visibility.Collapsed);
        this.Named("链接要不要跟着改");
        editor.Changed += Look;
        Look();
    }

    public void Leave() => editor.Changed -= Look;

    private void Look()
    {
        if (editor.Offer == shown) return;
        shown = editor.Offer;
        Children.Clear();
        Visibility = shown is null ? Visibility.Collapsed : Visibility.Visible;
        if (shown is not { } offer) return;
        var text = $"{offer.Links} 处链接还指着“{offer.Old}”";
        var words = Make.Words(text, Voice.Ui, 13.5);
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Polite);
        ToolTipService.SetToolTip(words, text);
        // 点它不拿走焦点，正写着的接着写。
        var change = new Button
        {
            Content = "跟着改…", FontSize = 13, Padding = new Thickness(12, 4, 12, 5), MinHeight = 0, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, AllowFocusOnInteraction = false,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        change.Click += (_, _) => hands.Relink(editor);
        var close = Flat.Icon(Glyph.Close, "不改", editor.ForgetOffer, 16).With(it => (it.Width, it.Height) = (28, 28));
        var line = Make.Line("*,Auto,Auto", 8, words, change, close);
        Children.Add(new Border
        {
            Child = line, Background = Worn.Brush(Use.Raised), BorderBrush = Worn.Brush(Use.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 10)),
            Padding = new Thickness(14, 6, 7, 6), Margin = new Thickness(12, 6, 12, 8), MaxWidth = 540,
        });
        FrameworkElementAutomationPeer.FromElement(words)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
