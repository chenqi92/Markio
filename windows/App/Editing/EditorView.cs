using Markio.Design;
using Markio.Handwriting;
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
    /// <summary>换样子时旧的一页交给新的一页的。文字、撤销、滚到哪里在 <see cref="Editor"/> 那里，不在这里。</summary>
    /// <param name="IsWriting">光标在纸上。</param>
    /// <param name="Ink">正写着的手写。</param>
    public readonly record struct Baton(bool IsWriting, InkSheet? Ink);

    private readonly MainWindow window;
    private readonly AppModel model;
    private readonly Baton baton;
    private readonly Grid body = new() { Background = Worn.Brush(Use.Page) };
    private readonly Grid paper = new();
    private readonly Flat more, format, side, ink, trouble, locked;
    private Editor? editor;
    private PageView? page;
    private LinkSuggest? suggest;
    private bool isLeft, isBegun;

    public DocId Id { get; }
    public Bar Bar { get; }
    public UIElement Body => body;

    public EditorView(MainWindow window, AppModel model, DocId id, Baton baton = default)
    {
        (this.window, this.model, Id, this.baton) = (window, model, id, baton);
        format = Flat.Icon(Glyph.Heading, "排版", () => { });
        side = Flat.Icon(Glyph.Outline, "大纲和链接", () => { });
        more = Flat.Icon(Glyph.More, "更多", () => { });
        ink = Flat.Icon(Glyph.InkPen, "手写", () => OpenInk((string?)null));
        trouble = Flat.Icon(Glyph.Trouble, "没存进去", () => { }, use: Use.Need);
        locked = Flat.Icon(Glyph.Locked, "只看不改", () => { });
        format.Click += (_, _) => FormatFlyout.Of(editor, () => page?.Write(), PickImage).ShowAt(format, new FlyoutShowOptions { ShowMode = FlyoutShowMode.Transient, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        side.Click += (_, _) => SideFlyout.Of(editor!).ShowAt(side, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        more.Click += (_, _) => More().ShowAt(more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        foreach (var (button, menu) in (IEnumerable<(Flat, Func<MenuFlyout>)>)[(trouble, Stuck), (locked, Unlock)])
        {
            button.Click += (_, _) => menu().ShowAt(button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        }
        Bar = new Bar("", trouble, locked, format, ink, side, more);
        Look();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(paper, 1);
        body.Children.Add(paper);
        body.Children.Add(Bar);
        paper.SizeChanged += (_, args) =>
        {
            if (editor is null) _ = model.Attempt(Begin);
            else if (args.NewSize.Width != args.PreviousSize.Width) editor.Use(Page());
        };
    }

    private PageStyle Page() => new(Worn.Look, Math.Max(200, Math.Floor(paper.ActualWidth)), paper.ActualWidth < 520, 1, Worn.Face);

    private async Task Begin()
    {
        if (isBegun) return;
        isBegun = true;
        if (await model.Edit(Id, Page(), new Ruler()) is not { } opened) return;
        if (isLeft)
        {
            // 读的时候已经走开了。
            model.Finish(opened.Close);
            return;
        }
        editor = opened;
        page = new PageView(editor) { Follow = Follow, OpenInk = Continue, Take = Take, Peek = key => suggest?.Peek(key) == true };
        suggest = new LinkSuggest(editor, page);
        paper.Children.Add(page);
        paper.Children.Add(suggest);
        editor.Changed += Look;
        page.Drawn += () =>
        {
            Tint();
            suggest.Follow();
        };
        Menus.Context(page, () => Here(page));
        Drops();
        model.Changed += Note;
        Look();
        if (baton.IsWriting) page.Write();
        if (baton.Ink is { } sheet) OpenInk(sheet);
        Reveal();
    }

    private void Note()
    {
        if (model.Card(Id) is { } card) editor?.Note(card);
    }

    /// <summary>存没存进去、锁没锁上，标题那一排跟着变。写不了的时候，写用的按钮都收起来。</summary>
    private void Look()
    {
        static Visibility When(bool isOn) => isOn ? Visibility.Visible : Visibility.Collapsed;
        var isLocked = editor?.IsLocked ?? model.Card(Id) is { } card && !model.CanWrite(card);
        (trouble.Visibility, locked.Visibility) = (When(editor?.Trouble is not null), When(isLocked));
        format.Visibility = ink.Visibility = When(!isLocked);
        if (editor?.Trouble is { } why) ToolTipService.SetToolTip(trouble.Named($"没存进去：{why.Message}"), why.Message);
        suggest?.Look();
        page?.Lock();
        // 锁上之前笔画已经存过了，再写也存不进去。
        if (isLocked && Pad is { } pad) body.Children.Remove(pad);
    }

    /// <summary>大标题是一条色带的时候，栏和它连成一片。</summary>
    private void Tint()
    {
        var isOn = page!.IsOnBand;
        Bar.Background = Worn.Brush(isOn ? Use.Bar : Use.Page);
        Bar.Ink(isOn ? Use.BarInk2 : Use.Ink2);
        if (!isOn) trouble.Ink(Use.Need);
    }

    /// <summary>从搜索、待办、指到某一节的链接点进来的，翻到那一处。</summary>
    public void Reveal()
    {
        if (editor?.Arrive() == true) page?.Write();
    }

    /// <summary>光标放回纸上。</summary>
    public void Write() => page?.Write();

    public bool IsWriting => page?.IsWriting == true;

    public void Save()
    {
        if (editor is { } now) model.Finish(now.Save);
    }

    /// <summary>写着的手写先放进文章里。没放成返回假，这时候别走，笔画还都在。</summary>
    public async Task<bool> PutInk() => Pad is not { } pad || await pad.Sheet.Save();

    public void Leave()
    {
        if (Depart() is { } now) model.Finish(now.Close);
    }

    /// <summary>换样子：这一页撤走，正写着的那一篇还开着，新的一页接过去。</summary>
    public Baton Detach()
    {
        var left = editor is null ? baton : new Baton(IsWriting, Pad?.Sheet);
        // 纸还在的时候叫，它要看看选着哪里、滚到哪里。
        editor?.Detach();
        Depart();
        return left;
    }

    /// <summary>不再听外面的动静。</summary>
    private Editor? Depart()
    {
        isLeft = true;
        if (editor is null) return null;
        model.Changed -= Note;
        editor.Changed -= Look;
        page?.Leave();
        return editor;
    }

    /// <summary>印在白纸上，夜里也用白天的颜色。</summary>
    public void Print()
    {
        if (editor is not { } now) return;
        _ = model.Attempt(() => Platform.Print(window, now.Card.Name, WebPage.Of(now.Card.Name, now.Draft.Text, Worn.Skin, Worn.Face, now.Pictures.Find)));
    }

    // 链接

    private void Follow(Goal goal) => _ = model.Attempt(async () =>
    {
        if (editor is null) return;
        if (goal.IsExternal)
        {
            if (!Uri.TryCreate(goal.Target, UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https" or "mailto")) throw new Trouble(TroubleCode.Other, $"打不开“{goal.Target}”");
            await Launcher.LaunchUriAsync(link);
            return;
        }
        if (goal.Target.Length == 0)
        {
            editor.Reveal(goal.Anchor);
            return;
        }
        var cards = await model.Library.Follow(goal.Target, Id);
        if (cards.Count == 0) throw new Trouble(TroubleCode.NotFound, $"找不到“{goal.Target}”");
        if ((cards.Count == 1 ? cards[0] : await Choose(cards)) is { } card) model.Show(card.Id, goal.Anchor);
    });

    /// <summary>有几篇同名的，让人挑一篇。</summary>
    private async Task<DocCard?> Choose(IReadOnlyList<DocCard> cards)
    {
        DocCard? chosen = null;
        ContentDialog dialog = null!;
        var rows = Make.Column(2);
        dialog = Menus.Dialog(body.XamlRoot, "有几篇都叫这个名字", rows);
        foreach (var card in cards)
        {
            rows.Children.Add(new Flat(Make.Words(card.Path, Voice.Ui, 14.5).With(it => it.Margin = new Thickness(10, 9, 10, 9)), card.Path, () =>
            {
                chosen = card;
                Menus.Close(dialog);
            }) { HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        dialog.CloseButtonText = "取消";
        await Menus.Show(dialog);
        return chosen;
    }

    // 菜单

    /// <summary>没存进去：为什么，再试一次，或者另存一份。</summary>
    private MenuFlyout Stuck() => Menus.Of(
        Menus.Note(editor!.Trouble?.Message ?? "已经存进去了"),
        Menus.Split(),
        editor.IsLocked ? Writable() : Menus.Item("再试一次", Glyph.Sync, () => model.Finish(editor.Retry)),
        Copies());

    private MenuFlyout Unlock() => Menus.Of(Writable(), Copies());

    private MenuFlyoutItem Writable() => Menus.Item("改成可以写", Glyph.Unlocked, () => _ = model.Attempt(() => model.SetReadOnly(editor!.Card.Place, false)));

    /// <summary>另存一份，放到哪个能写的来源里。</summary>
    private MenuFlyoutSubItem? Copies() => model.Writable.ToList() is { Count: > 0 } all
        ? Menus.Sub("另存一份", Glyph.Doc, all.Select(place => Menus.Item(place.Name, PlaceViews.Glyph(place), () => _ = model.Attempt(() => editor!.SaveCopy(place.Id)))))
        : null;

    private MenuFlyout More() => Menus.Of(
        editor!.IsLocked ? null : Menus.Item("插入图片", Glyph.Image, PickImage),
        editor.IsLocked ? null : Menus.Split(),
        Menus.Item("复制全文", Glyph.Doc, () =>
        {
            var parcel = new DataPackage();
            parcel.SetText(editor.Draft.Text.Replace("\n", "\r\n"));
            Clipboard.SetContent(parcel);
        }),
        Menus.Item("打印或存成 PDF", Glyph.Print, Print, keys: "Ctrl+P"),
        Menus.Item("以前的版本", Glyph.History, () => _ = model.Attempt(() => HistoryDialog.Show(body.XamlRoot, editor))),
        editor.IsLocked ? null : Menus.Item("改名", Glyph.Edit, () => DocRows.Rename(model, editor.Card, body.XamlRoot)),
        editor.IsLocked ? null : Menus.Split(),
        editor.IsLocked ? null : Menus.Item("删除", Glyph.Bin, () => model.Trash(editor.Card), Use.Bad));

    /// <summary>右键。点在链接上的，先给打开链接。</summary>
    private MenuFlyout Here(PageView page)
    {
        var goal = page.GoalAt(page.LastPoint);
        var hasWords = page.Chosen.Length > 0;
        MenuFlyoutItemBase?[] open = goal is null ? [] : [Menus.Item("打开链接", Glyph.Link, () => Follow(goal)), Menus.Split()];
        var copy = Menus.Item("复制", null, page.Copy, keys: "Ctrl+C").With(it => it.IsEnabled = hasWords);
        var all = Menus.Item("全选", null, page.ChooseAll, keys: "Ctrl+A");
        if (editor!.IsLocked) return Menus.Of([.. open, copy, all]);
        return Menus.Of([.. open,
            Menus.Item("剪切", null, page.Cut, keys: "Ctrl+X").With(it => it.IsEnabled = hasWords),
            copy,
            Menus.Item("粘贴", null, page.Paste, keys: "Ctrl+V"),
            all,
            Menus.Split(),
            Menus.Sub("标题", Glyph.Heading, FormatItem.Headings.Select(Item)),
            Menus.Sub("字", Glyph.Bold, FormatItem.Marks.Select(Item)),
            Menus.Sub("段落", Glyph.Bullets, FormatItem.Blocks.Select(Item).Append(Menus.Item("表格", Glyph.Table, () => editor!.Press(FormatItem.Table))))]);
    }

    private MenuFlyoutItem Item(FormatItem item) => Menus.Item(item.Name, item.Glyph, () => editor!.Press(item.Does), keys: item.Keys);

    // 图片

    private void PickImage() => _ = model.Attempt(async () =>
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
        paper.DragOver += (_, args) => args.AcceptedOperation = !editor!.IsLocked && args.DataView.Contains(StandardDataFormats.StorageItems) ? DataPackageOperation.Copy : DataPackageOperation.None;
        paper.Drop += (sender, args) =>
        {
            if (editor!.IsLocked) return;
            var wait = args.GetDeferral();
            _ = model.Attempt(async () =>
            {
                try
                {
                    await Take(args.DataView);
                }
                finally
                {
                    wait.Complete();
                }
            });
        };
    }

    // 手写

    private InkPad? Pad => body.Children.OfType<InkPad>().FirstOrDefault();

    private void Continue(string target) => _ = model.Attempt(async () =>
    {
        if (await model.Library.Locate(target, Id) is { } path) OpenInk(path);
    });

    /// <param name="path">已经有的那一张，空的就是新的一张。</param>
    private void OpenInk(string? path)
    {
        if (editor is not null) OpenInk(new InkSheet(editor, path));
    }

    /// <summary>铺满这一栏来写。写好了还是原来的样子。</summary>
    private void OpenInk(InkSheet sheet)
    {
        if (editor is not { IsLocked: false } || Pad is not null) return;
        InkPad pad = null!;
        pad = new InkPad(model, sheet, () =>
        {
            body.Children.Remove(pad);
            page?.Write();
        });
        Grid.SetRowSpan(pad, 2);
        body.Children.Add(pad);
    }
}
