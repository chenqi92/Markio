using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Markio.Ui.Editing;

/// <summary>打开的一篇：顶上一条，底下是纸。读到了再显示。</summary>
internal sealed partial class EditorView : IPane
{
    private readonly MainWindow window;
    private readonly AppModel model;
    private readonly Grid body = new() { Background = Worn.Brush(Use.Page) };
    private readonly Grid paper = new();
    private readonly Flat more, format, side;
    private Editor? editor;
    private PageView? page;
    private LinkSuggest? suggest;
    private bool isLeft;

    public DocId Id { get; }
    public Bar Bar { get; }
    public UIElement Body => body;

    public EditorView(MainWindow window, AppModel model, DocId id)
    {
        (this.window, this.model, Id) = (window, model, id);
        format = Flat.Icon(Glyph.Heading, "排版", () => { });
        side = Flat.Icon(Glyph.Outline, "大纲和链接", () => { });
        more = Flat.Icon(Glyph.More, "更多", () => { });
        var ink = Flat.Icon(Glyph.InkPen, "手写", () => OpenInk(null));
        foreach (var button in (Flat[])[format, side, more, ink]) button.AllowFocusOnInteraction = false;
        format.Click += (_, _) => FormatFlyout.Of(editor, () => page?.Write(), PickImage).ShowAt(format, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Transient, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        side.Click += (_, _) => SideFlyout.Of(editor!).ShowAt(side, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        more.Click += (_, _) => More().ShowAt(more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        Bar = new Bar("", format, ink, side, more);
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(paper, 1);
        body.Children.Add(paper);
        body.Children.Add(Bar);
        paper.SizeChanged += (_, args) =>
        {
            if (editor is null) Begin();
            else if (args.NewSize.Width != args.PreviousSize.Width) editor.Use(Page());
        };
    }

    private PageStyle Page() => new(Worn.Look, Math.Max(200, Math.Floor(paper.ActualWidth)), paper.ActualWidth < 520, 1, Worn.Face);

    private bool isBegun;

    private async void Begin()
    {
        if (isBegun) return;
        isBegun = true;
        // 刚关掉的那一篇存好了再打开。
        await model.Finished();
        if (await model.Attempt(() => model.Library.Open(Id)) is not { } opened || isLeft) return;
        editor = new Editor(model, opened, Page(), new Ruler());
        page = new PageView(editor) { Follow = Follow, OpenInk = Continue, Take = Take, Peek = key => suggest?.Peek(key) == true };
        suggest = new LinkSuggest(editor, page);
        paper.Children.Add(page);
        paper.Children.Add(suggest);
        editor.Changed += suggest.Look;
        page.Drawn += () =>
        {
            Tint();
            suggest.Follow();
        };
        Menus.Context(page, () => Here(page));
        Drops();
        model.Changed += Note;
        Reveal();
    }

    private void Note()
    {
        if (model.Card(Id) is { } card) editor?.Note(card);
    }

    /// <summary>大标题是一条色带的时候，栏和它连成一片。</summary>
    private void Tint()
    {
        var isOn = page!.IsOnBand;
        Bar.Background = Worn.Brush(isOn ? Use.Bar : Use.Page);
        Bar.Ink(isOn ? Use.BarInk2 : Use.Ink2);
    }

    /// <summary>从搜索、待办点进来的，翻到那一处。</summary>
    public void Reveal()
    {
        if (editor is null || model.Place is not { } place) return;
        model.Place = null;
        editor.Reveal(place);
        page?.Write();
    }

    public void Save()
    {
        if (editor is { } now) model.Finish(now.Save);
    }

    public void Leave()
    {
        isLeft = true;
        if (editor is not { } now) return;
        model.Changed -= Note;
        model.Finish(now.Close);
    }

    /// <summary>印在白纸上，夜里也用白天的颜色。</summary>
    public void Print()
    {
        if (editor is not { } now) return;
        _ = model.Attempt(() => Platform.Print(window, now.Card.Name, WebPage.Of(now.Card.Name, now.Draft.Text, Worn.Skin, Worn.Face, now.Pictures.Find)));
    }

    // 链接

    private async void Follow(Goal goal)
    {
        if (editor is null) return;
        if (goal.IsExternal)
        {
            await model.Attempt(async () =>
            {
                if (!Uri.TryCreate(goal.Target, UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https" or "mailto")) throw new Trouble(TroubleCode.Other, $"打不开“{goal.Target}”");
                await Launcher.LaunchUriAsync(link);
            });
            return;
        }
        if (goal.Target.Length == 0)
        {
            editor.Reveal(goal.Anchor);
            return;
        }
        if (await model.Attempt(() => model.Library.Follow(goal.Target, Id)) is not { } cards) return;
        if (cards.Count == 0) model.Say($"找不到“{goal.Target}”");
        else if (cards.Count == 1) model.Show(cards[0].Id);
        else await Choose(cards);
    }

    private async Task Choose(IReadOnlyList<DocCard> cards)
    {
        ContentDialog dialog = null!;
        var rows = Make.Column(2);
        dialog = Menus.Dialog(body.XamlRoot, "有几篇都叫这个名字", rows);
        foreach (var card in cards)
        {
            rows.Children.Add(new Flat(Make.Words(card.Path, Voice.Ui, 14.5).With(it => it.Margin = new Thickness(10, 9, 10, 9)), card.Path, () =>
            {
                dialog.Hide();
                model.Show(card.Id);
            }) { HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        dialog.CloseButtonText = "取消";
        await dialog.ShowAsync();
    }

    // 菜单

    private MenuFlyout More() => Menus.Of(
        Menus.Item("插入图片", Glyph.Image, PickImage),
        Menus.Split(),
        Menus.Item("复制全文", Glyph.Doc, () =>
        {
            var parcel = new DataPackage();
            parcel.SetText(editor!.Draft.Text.Replace("\n", "\r\n"));
            Clipboard.SetContent(parcel);
        }),
        Menus.Item("打印或存成 PDF", Glyph.Print, Print, keys: "Ctrl+P"),
        Menus.Item("以前的版本", Glyph.History, () => _ = HistoryDialog.Show(body.XamlRoot, editor!)),
        Menus.Item("改名", Glyph.Edit, () => DocRows.Rename(model, editor!.Card, body.XamlRoot)),
        Menus.Split(),
        Menus.Item("删除", Glyph.Bin, () => model.Trash(editor!.Card), Use.Bad));

    /// <summary>右键。点在链接上的，先给打开链接。</summary>
    private MenuFlyout Here(PageView page)
    {
        var goal = page.GoalAt(page.LastPoint);
        var hasWords = page.Chosen.Length > 0;
        return Menus.Of(
            goal is null ? null : Menus.Item("打开链接", Glyph.Link, () => Follow(goal)),
            goal is null ? null : Menus.Split(),
            Menus.Item("剪切", null, page.Cut, keys: "Ctrl+X").With(it => it.IsEnabled = hasWords),
            Menus.Item("复制", null, page.Copy, keys: "Ctrl+C").With(it => it.IsEnabled = hasWords),
            Menus.Item("粘贴", null, page.Paste, keys: "Ctrl+V"),
            Menus.Item("全选", null, page.ChooseAll, keys: "Ctrl+A"),
            Menus.Split(),
            Menus.Sub("标题", Glyph.Heading, FormatItem.Headings.Select(Item)),
            Menus.Sub("字", Glyph.Bold, FormatItem.Marks.Select(Item)),
            Menus.Sub("段落", Glyph.Bullets, FormatItem.Blocks.Select(Item).Append(Menus.Item("表格", Glyph.Table, () => editor!.Press(FormatItem.Table)))));
    }

    private MenuFlyoutItem Item(FormatItem item) => Menus.Item(item.Name, item.Glyph, () => editor!.Press(item.Does), keys: item.Keys);

    // 图片

    private async void PickImage() => await model.Attempt(async () =>
    {
        foreach (var path in await Platform.PickImages(window)) await Images.Attach(editor!, path);
        page?.Write();
    });

    /// <summary>粘贴的是图，或者图片文件。</summary>
    private async Task<bool> Take(DataPackageView found)
    {
        if (found.Contains(StandardDataFormats.StorageItems))
        {
            var images = (await found.GetStorageItemsAsync()).Select(it => it.Path).Where(Images.IsImage).ToList();
            foreach (var path in images) await Images.Attach(editor!, path);
            if (images.Count > 0) return true;
        }
        // 从网页、文档里复制的一段，字和图都有，要的是字。
        if (found.Contains(StandardDataFormats.Text) || !found.Contains(StandardDataFormats.Bitmap)) return false;
        using var stream = await (await found.GetBitmapAsync()).OpenReadAsync();
        using var whole = new MemoryStream();
        await stream.AsStreamForRead().CopyToAsync(whole);
        await Images.Attach(editor!, await Platform.Png(whole.ToArray()), ".png");
        return true;
    }

    private void Drops()
    {
        paper.AllowDrop = true;
        paper.DragOver += (_, args) => args.AcceptedOperation = args.DataView.Contains(StandardDataFormats.StorageItems) ? DataPackageOperation.Copy : DataPackageOperation.None;
        paper.Drop += async (_, args) =>
        {
            var wait = args.GetDeferral();
            await model.Attempt(() => Take(args.DataView));
            wait.Complete();
        };
    }

    // 手写

    private async void Continue(string target)
    {
        string? path = null;
        await model.Attempt(async () => { path = await model.Library.Locate(target, Id); });
        if (path is not null) OpenInk(path);
    }

    /// <summary>铺满这一栏来写。写好了还是原来的样子。</summary>
    private void OpenInk(string? path)
    {
        if (editor is null || body.Children.OfType<InkPad>().Any()) return;
        InkPad pad = null!;
        pad = new InkPad(editor, path, () =>
        {
            body.Children.Remove(pad);
            page?.Write();
        });
        Grid.SetRowSpan(pad, 2);
        body.Children.Add(pad);
    }
}
