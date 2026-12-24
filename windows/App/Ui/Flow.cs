using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Markio.Ui;

/// <summary>一个挨一个摆，摆不下了换一行。</summary>
internal sealed partial class Flow : Panel
{
    public double Gap { get; init; } = 6;

    protected override Size MeasureOverride(Size room)
    {
        foreach (var one in Children) one.Measure(new Size(room.Width, double.PositiveInfinity));
        return Walk(room.Width, (_, _) => { });
    }

    protected override Size ArrangeOverride(Size room)
    {
        Walk(room.Width, (one, box) => one.Arrange(box));
        return room;
    }

    private Size Walk(double room, Action<UIElement, Rect> put)
    {
        var (x, y, high, wide) = (0.0, 0.0, 0.0, 0.0);
        foreach (var one in Children)
        {
            var size = one.DesiredSize;
            if (size.Width <= 0 || size.Height <= 0) continue;
            if (x > 0 && x + size.Width > room) (x, y, high) = (0, y + high + Gap, 0);
            put(one, new Rect(x, y, size.Width, size.Height));
            (x, high) = (x + size.Width + Gap, Math.Max(high, size.Height));
            wide = Math.Max(wide, x - Gap);
        }
        return new Size(double.IsInfinity(room) ? wide : Math.Min(room, wide), y + high);
    }
}
