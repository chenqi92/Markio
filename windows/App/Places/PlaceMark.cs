using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>来源后面的记号：在同步就转，要做的多就数着，没同步成就亮一下，平常什么都没有。自己跟着变，不用整行重搭。</summary>
internal sealed partial class PlaceMark : ContentControl
{
    private readonly AppModel model;
    private readonly PlaceId place;
    private (bool, Progress?, string?) shown;

    public PlaceMark(AppModel model, PlaceId place)
    {
        (this.model, this.place) = (model, place);
        (VerticalAlignment, IsTabStop) = (VerticalAlignment.Center, false);
        Look();
        Loaded += (_, _) =>
        {
            // 挪来挪去时会连着叫两次，只听一份。
            model.StatusChanged -= Look;
            model.StatusChanged += Look;
            Look();
        };
        Unloaded += (_, _) => model.StatusChanged -= Look;
    }

    private void Look()
    {
        var status = model.Status.GetValueOrDefault(place);
        var now = (status is { IsSyncing: true }, status?.Progress, status?.Trouble);
        if (now == shown) return;
        shown = now;
        Content = now switch
        {
            (_, { } work, _) => Make.Digits($"{work.Done} / {work.All}", 12.5).Named($"正在同步，{work.All} 件做完了 {work.Done} 件"),
            (true, _, _) => new ProgressRing { Width = 14, Height = 14, Foreground = Worn.Brush(Use.Ink3), VerticalAlignment = VerticalAlignment.Center }.Named("正在同步"),
            (_, _, { } trouble) => Trouble(trouble),
            _ => null,
        };
    }

    private static UIElement Trouble(string why)
    {
        var mark = Make.Icon(Glyph.Trouble, 17, Use.Need).Named(why);
        ToolTipService.SetToolTip(mark, why);
        return mark;
    }
}
