using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>删掉的都在这里，放回去还是原来那一篇。</summary>
internal sealed partial class BinView : IPane
{
    private readonly AppModel model;
    private readonly ListPane pane;
    private readonly Flat clear;
    private IReadOnlyList<Binned> all = [];

    public Bar Bar => pane.Bar;
    public UIElement Body => pane;

    public BinView(AppModel model)
    {
        this.model = model;
        clear = Flat.Icon(Glyph.Bin, "清空", () => _ = model.Attempt(Ask)).With(it => it.IsEnabled = false);
        pane = new ListPane(new Bar("回收站", clear));
        model.Changed += Look;
        Look();
    }

    public void Leave() => model.Changed -= Look;

    private void Look() => _ = model.Attempt(Fetch);

    private async Task Fetch()
    {
        if (!model.IsLoaded) return;
        all = await model.Library.Binned();
        clear.IsEnabled = all.Count > 0;
        if (all.Count == 0) pane.Show(Make.Empty(Glyph.Bin, "回收站是空的"));
        else pane.Show([.. all.Select((one, at) => new Rows.Item((one, one.Date.Short(), at == 0), () => ListPane.Row(Row(one), at == 0)))]);
    }

    private Grid Row(Binned one)
    {
        var place = PlaceViews.Differ(model) && model.PlaceOf(one.Place) is { } own ? Make.Icon(PlaceViews.Glyph(own), 16, Use.Ink3) : null;
        var back = Flat.Icon(Glyph.Undo, "放回", () => model.Run(() => model.Library.Restore(one)), use: Use.Accent).Named($"放回：{one.Name}");
        var words = Make.Column(4, Make.Words(one.Name, Voice.Text, Worn.Skin.Type.RowSize, 600), one.Folder.Length == 0 ? null : Make.Words(one.Folder, Voice.Ui, 13, use: Use.Ink3));
        words.VerticalAlignment = VerticalAlignment.Center;
        var row = Make.Line("*,Auto,Auto,Auto", 10, words, place, Make.Digits(one.Date.Short(), 12.5), back);
        (row.Padding, row.MinHeight) = (new Thickness(12, 9, 4, 9), 48);
        return row;
    }

    private async Task Ask()
    {
        if (await Menus.Ask(pane.XamlRoot, "清空回收站？", $"{all.Count} 个文件，删掉就找不回来了。", "清空")) model.Run(model.Library.EmptyBin);
    }
}
