using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>写着字的小按钮。</summary>
internal static class Press
{
    /// <param name="isMain">最该点的那一个。</param>
    public static Button Of(string name, Action act, bool isMain = false, bool isEnabled = true)
    {
        var button = new Button { Content = name, FontSize = 13, Padding = new Thickness(12, 4, 12, 5), MinHeight = 0, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, IsEnabled = isEnabled };
        if (isMain) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Click += (_, _) => act();
        return button;
    }
}
