using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>浮出来的一块板，边和角跟着主题。</summary>
internal static class Panels
{
    public static Style Of(Thickness padding, double width) => new(typeof(FlyoutPresenter))
    {
        Setters =
        {
            new Setter(Control.PaddingProperty, padding), new Setter(FrameworkElement.MaxWidthProperty, width), new Setter(FrameworkElement.MinWidthProperty, 0.0),
            new Setter(Control.BackgroundProperty, Worn.Brush(Use.Raised)), new Setter(Control.BorderBrushProperty, Worn.Brush(Use.Line)), new Setter(Control.CornerRadiusProperty, new CornerRadius(Math.Min(Worn.Skin.RadiusLarge, 12))),
        },
    };
}
