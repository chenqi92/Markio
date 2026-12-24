using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>念给读屏听。屏幕上变了什么，系统不会自己去念，要告诉它。</summary>
internal static class Aloud
{
    /// <summary>一件事做完了、没做成，念一句。前一句没念完的不念了。</summary>
    /// <param name="on">一直摆着的一个控件。一格一格的板子系统不认，在它上面念不出声。</param>
    public static void Say(Control on, string words) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(on)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, words, "markio");

    /// <summary>这几个字一出来、一变就念。</summary>
    public static void Follow(TextBlock words, AutomationLiveSetting how = AutomationLiveSetting.Polite)
    {
        AutomationProperties.SetLiveSetting(words, how);
        words.Loaded += (_, _) => Tell(words);
        words.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => Tell(words));
    }

    public static void Tell(TextBlock words)
    {
        if (words.IsLoaded && words.Text.Length > 0) FrameworkElementAutomationPeer.CreatePeerForElement(words)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}

/// <summary>看不见的一格，按钮要换掉的时候键盘先停在这里，要念的也在它上面念。</summary>
internal sealed partial class Nook : ContentControl
{
    public Nook() => (Width, Height, IsTabStop, UseSystemFocusVisuals) = (0, 0, true, false);

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
