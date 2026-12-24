using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Markio.Ui;

/// <summary>左边说的是什么，右边是能动的那一格。窄了就上下摆，那一格不会伸到窗口外头。</summary>
internal sealed partial class Pair : Panel
{
    private const double Side = 340, Gap = 12, Least = 480;

    private readonly TextBlock? name;
    private readonly FrameworkElement what;

    /// <param name="isTop">右边不止一行的，名字对着第一行。</param>
    public Pair(string name, FrameworkElement what, bool isTop = false)
    {
        (this.what, Margin) = (what, new Thickness(0, 12, 0, 0));
        if (name.Length > 0) Children.Add(this.name = Make.Words(name, Voice.Ui, 14.5).With(it => (it.VerticalAlignment, it.Margin) = isTop ? (VerticalAlignment.Top, new Thickness(0, 6, 0, 0)) : (VerticalAlignment.Center, default)));
        Children.Add(what);
    }

    private static bool IsStacked(double wide) => wide < Least;

    protected override Size MeasureOverride(Size room)
    {
        var (wide, isStacked) = (double.IsInfinity(room.Width) ? Least : room.Width, IsStacked(room.Width));
        name?.Measure(new Size(isStacked ? wide : wide - Side - Gap, double.PositiveInfinity));
        what.Measure(new Size(isStacked ? wide : Side, double.PositiveInfinity));
        var high = name?.DesiredSize.Height ?? 0;
        return new Size(wide, isStacked ? Above + what.DesiredSize.Height : Math.Max(high, what.DesiredSize.Height));
    }

    /// <summary>上下摆的时候，名字占去多高。</summary>
    private double Above => name is null ? 0 : name.DesiredSize.Height + 6;

    protected override Size ArrangeOverride(Size room)
    {
        if (IsStacked(room.Width))
        {
            name?.Arrange(new Rect(0, 0, room.Width, name.DesiredSize.Height));
            what.Arrange(new Rect(0, Above, room.Width, what.DesiredSize.Height));
        }
        else
        {
            name?.Arrange(new Rect(0, 0, room.Width - Side - Gap, room.Height));
            what.Arrange(new Rect(room.Width - Side, 0, Side, room.Height));
        }
        return room;
    }
}

/// <summary>一样宽的几格排成几行，窄了一行就少摆几个。</summary>
internal sealed partial class Tiles : Panel
{
    private const double Across = 14, Down = 16;

    /// <summary>一格至少这么宽；一行最多几格。</summary>
    public double Least { get; init; } = 120;
    public int Most { get; init; } = 4;

    private (int Count, double Wide) Cells(double room) => Math.Clamp((int)((room + Across) / (Least + Across)), 1, Most) is var count ? (count, (room - Across * (count - 1)) / count) : default;

    protected override Size MeasureOverride(Size room)
    {
        var whole = double.IsInfinity(room.Width) ? Most * (Least + Across) - Across : room.Width;
        foreach (var one in Children) one.Measure(new Size(Cells(whole).Wide, double.PositiveInfinity));
        return new Size(whole, Walk(whole, (_, _) => { }));
    }

    protected override Size ArrangeOverride(Size room)
    {
        Walk(room.Width, (one, box) => one.Arrange(box));
        return room;
    }

    private double Walk(double room, Action<UIElement, Rect> put)
    {
        var ((count, wide), top) = (Cells(room), 0.0);
        foreach (var row in Children.Chunk(count))
        {
            var high = row.Max(one => one.DesiredSize.Height);
            foreach (var (at, one) in row.Index()) put(one, new Rect(at * (wide + Across), top, wide, high));
            top += high + Down;
        }
        return Math.Max(0, top - Down);
    }
}
