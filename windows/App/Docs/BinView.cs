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
        clear = Flat.Icon(Glyph.Bin, "清空", Ask).With(it => it.IsEnabled = false);
        pane = new ListPane(new Bar("回收站", clear));
        model.Changed += Fetch;
        Fetch();
    }

    public void Leave() => model.Changed -= Fetch;

    private async void Fetch()
    {
        if (!model.IsLoaded || await model.Attempt(model.Library.Binned) is not { } now) return;
        all = now;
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

    private async void Ask()
    {
        var dialog = Menus.Dialog(pane.XamlRoot, "清空回收站？", Make.Words($"{all.Count} 个文件，删掉就找不回来了。", Voice.Ui, 14, use: Use.Ink2, lines: 2));
        (dialog.PrimaryButtonText, dialog.CloseButtonText, dialog.DefaultButton) = ("清空", "取消", ContentDialogButton.Close);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) model.Run(model.Library.EmptyBin);
    }
}
