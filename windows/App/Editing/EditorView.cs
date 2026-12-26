using Markio.Design;
using Markio.Handwriting;
using Markio.Ui.Code;
using Markio.Ui.Find;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace Markio.Ui.Editing;

/// <summary>打开的一篇：源码、对照、排版三种看法，上面查找那一条，右边大纲那一栏。换到别的标签时整个藏起来，回来还是原样。</summary>
internal sealed partial class EditorView : IPane
{
    /// <summary>换样子时旧的一页交给新的一页的。文字、撤销、滚到哪里在 <see cref="Editor"/> 那里，不在这里。</summary>
    /// <param name="IsWriting">光标在纸上。</param>
    /// <param name="Ink">正写着的手写。</param>
    /// <param name="HasCard">摆着卡片，键盘还回到它上面。</param>
    public readonly record struct Baton(bool IsWriting, InkSheet? Ink, bool HasCard = false);

    private readonly MainWindow window;
    private readonly AppModel model;
    private readonly Hands hands;
    private readonly Baton baton;
    private readonly Grid body = new() { Background = Worn.Brush(Use.Page) }, stage = new(), paper = new();
    private readonly StackPanel topDeck = new();
    private readonly Border coding = new(), side = new();
    private readonly Seam seam;
    private readonly Flat trouble, locked, outline, ask, more;
    private readonly ViewSwitch views;
    private readonly FormatRow format;
    private Editor? editor;
    private PageView? page;
    private CodeView? code;
    private ChoiceList? suggest;
    private SelectionFormatBar? selectionBar;
    private PageHoverChrome? hoverChrome;
    private RichBlocksPanel? richBlocks;
    private FindBar? find;
    private OutlineView? beside;
    private OfferLine? offer;
    private LightboxView? lightbox;
    private bool isLeft, isBegun, isCodeLeading;

    /// <summary>现在铺着的是哪一种。窄的时候说是对照，铺的只有源码。</summary>
    private ViewMode? laid;

    public DocId Id { get; }
    public Bar Bar { get; }
    public UIElement Body => body;

    /// <summary>光标挪了、读出来了，底下那一条要跟着变。</summary>
    public event Action? Moved;

    public EditorView(MainWindow window, AppModel model, Hands hands, DocId id, Baton baton = default)
    {
        (this.window, this.model, this.hands, Id, this.baton) = (window, model, hands, id, baton);
        outline = Flat.Icon(Glyph.Outline, Acts.One(Does.Outline).Tip, Outline);
        ask = Flat.Icon(Glyph.Chat, Acts.Chat.Tip, () => hands.ShowChat(!hands.IsChatOut));
        more = Flat.Icon(Glyph.More, "更多", () => { });
        trouble = Flat.Icon(Glyph.Trouble, "没存进去", () => { }, use: Use.Need);
        locked = Flat.Icon(Glyph.Locked, "只看不改", () => { });
        views = new ViewSwitch(hands);
        format = new FormatRow(hands, Write);
        foreach (var (button, menu) in (IEnumerable<(Flat, Func<MenuFlyout>)>)[(more, More), (trouble, Stuck), (locked, Unlock)])
        {
            button.Click += (_, _) =>
            {
                if (editor is not null) menu().ShowAt(button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
            };
        }
        Bar = new Bar("", trouble, locked, views, outline, ask, more) { Row = format };
        seam = new Seam(stage, x =>
        {
            hands.Memory.Split = x / Math.Max(1, stage.ActualWidth);
            Settle();
        }, () =>
        {
            hands.Memory.Split = 0.5;
            Settle();
        }) { HorizontalAlignment = HorizontalAlignment.Left };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        stage.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        stage.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(paper, 1);
        foreach (var one in (UIElement[])[coding, paper, seam]) stage.Children.Add(one);
        Grid.SetColumnSpan(seam, 2);
        Grid.SetRow(stage, 1);
        Grid.SetColumn(side, 1);
        Grid.SetRowSpan(side, 3);
        body.Children.Add(stage);
        body.Children.Add(side);
        Look();
        coding.PointerEntered += (_, _) => isCodeLeading = true;
        paper.PointerEntered += (_, _) => isCodeLeading = false;
        body.SizeChanged += (_, _) => Settle();
        stage.SizeChanged += (_, _) => Settle();
        paper.SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width != args.PreviousSize.Width && laid is ViewMode.Page or ViewMode.Both) editor?.Use(Page());
        };
        Drops();
    }

    // 铺开

    private PageStyle Page()
    {
        // 纸还没摆上来的时候，先照它会有多宽来。
        var room = Math.Max(200, Math.Floor(paper.ActualWidth > 1 ? paper.ActualWidth : stage.ActualWidth));
        return new(Worn.Look, room, room < 520, hands.Memory.Zoom, Worn.Face);
    }

    private CodeStyle Style() => new(Worn.Look, hands.Memory.Zoom, hands.Memory.WrapsLines, hands.Memory.ShowsBlanks);

    private async Task Begin()
    {
        if (isBegun) return;
        isBegun = true;
        if (await model.Edit(Id, Page(), new Ruler()) is not { } opened) return;
        if (isLeft)
        {
            // 读的时候已经走开了。标签还在的，回来再接着用；不在的关掉。
            if (model.Tabs[Id] is null) model.Finish(opened.Close);
            else opened.Detach();
            return;
        }
        editor = opened;
        editor.Changed += Look;
        editor.Reach = hands.Run;
        editor.IsDim = isDim;
        model.Changed += Note;
        if (model.Assistant is { } assistant) assistant.Changed += Look;
        find = new FindBar(editor) { Closed = Write };
        richBlocks = new RichBlocksPanel(editor, hands);
        topDeck.Children.Clear();
        topDeck.Children.Add(find);
        topDeck.Children.Add(richBlocks);
        Grid.SetColumn(topDeck, 0);
        if (!body.Children.Contains(topDeck)) body.Children.Add(topDeck);
        offer = new OfferLine(editor, hands);
        Grid.SetRow(offer, 2);
        body.Children.Add(offer);
        Settle();
        Look();
        Moved?.Invoke();
        if (baton.IsWriting) Write();
        if (baton.Ink is { } sheet) OpenInk(sheet);
        if (model.Chat?.ErrandOf(Id) is { } errand) Put(errand, baton.HasCard);
        Reveal();
    }

    /// <summary>照现在多宽、哪一种看法摆好。宽窄变了、设置变了都叫它。</summary>
    public void Settle()
    {
        if (stage.ActualWidth < 1) return;
        if (editor is not { } own)
        {
            _ = model.Attempt(Begin);
            return;
        }
        SettleSide(own);
        var room = Math.Max(1, body.ActualWidth - (side.Child is null ? 0 : OutlineView.Wide + 1));
        var mode = Perch.Fit(own.Mode, room);
        if (mode != laid) Lay(own, mode);
        var left = Perch.Split(hands.Memory.Split, room);
        (stage.ColumnDefinitions[0].Width, stage.ColumnDefinitions[1].Width) = mode switch
        {
            ViewMode.Source => (new GridLength(1, GridUnitType.Star), new GridLength(0)),
            ViewMode.Page => (new GridLength(0), new GridLength(1, GridUnitType.Star)),
            _ => (new GridLength(left), new GridLength(1, GridUnitType.Star)),
        };
        (seam.Visibility, seam.Margin) = (mode == ViewMode.Both ? Visibility.Visible : Visibility.Collapsed, new Thickness(left - Seam.Wide / 2, 0, 0, 0));
        code?.Dress(Style());
        if (mode != ViewMode.Source && paper.ActualWidth > 1) own.Use(Page());
        Follow(isFresh: false);
    }

    private void Lay(Editor own, ViewMode mode)
    {
        var wasWriting = IsWriting;
        // 旧的两面还在的时候叫，它要看看选着哪里、滚到哪里。
        if (laid is not null) own.Detach();
        TakeDown();
        laid = mode;
        if (own.Mode == ViewMode.Both && mode == ViewMode.Source) own.Lead(isCoding: true);
        if (mode != ViewMode.Page) coding.Child = code = NewCode(own);
        if (mode != ViewMode.Source) NewPage(own);
        isCodeLeading = own.IsCoding;
        if (wasWriting) Write();
    }

    private CodeView NewCode(Editor own)
    {
        var made = new CodeView(own, Style()) { Take = Take, Menu = HereInCode, Zoomed = step => hands.Scale(Zoom.Next(hands.Memory.Zoom, step)) };
        made.Focused += isIn =>
        {
            if (!isIn) return;
            isCodeLeading = true;
            own.Lead(isCoding: true);
            Tell();
        };
        made.Moved += Tell;
        made.Scrolled += () =>
        {
            if (isCodeLeading && page is not null && laid == ViewMode.Both) page.Align(made.Perch);
            Follow(isFresh: false);
        };
        return made;
    }

    private void NewPage(Editor own)
    {
        var made = page = new PageView(own) { Follow = Follow, OpenInk = Continue, OpenPhoto = ShowLightbox, Take = Take, Peek = key => suggest?.Peek(key) == true, Zoomed = step => hands.Scale(Zoom.Next(hands.Memory.Zoom, step)) };
        suggest = new ChoiceList(own, made);
        hoverChrome = new PageHoverChrome(own, made, hands);
        selectionBar = new SelectionFormatBar(own, made, hands);
        paper.Children.Add(made);
        paper.Children.Add(hoverChrome);
        paper.Children.Add(selectionBar);
        paper.Children.Add(suggest);
        made.Focused += isIn =>
        {
            if (!isIn)
            {
                selectionBar?.HideNow();
                return;
            }
            isCodeLeading = false;
            own.Lead(isCoding: false);
            Tell();
        };
        made.Moved += () =>
        {
            selectionBar?.Update();
            Tell();
        };
        made.Drawn += () =>
        {
            suggest?.Follow();
            selectionBar?.HideNow();
            hoverChrome?.HideHandles();
            Follow(isFresh: false);
            if (!isCodeLeading && laid == ViewMode.Both) code?.Align(made.Perch);
        };
        Menus.Context(made, () => Here(made));
    }

    private void TakeDown()
    {
        hoverChrome?.Leave();
        selectionBar?.HideNow();
        page?.Leave();
        code?.Leave();
        paper.Children.Clear();
        coding.Child = null;
        (page, code, suggest, selectionBar, hoverChrome, laid) = (null, null, null, null, null, null);
    }

    /// <summary>光标挪了：底下那一条、大纲里停在哪一节跟着变。</summary>
    private void Tell()
    {
        beside?.Look();
        Moved?.Invoke();
    }

    /// <summary>换一种看法。</summary>
    public void Turn(ViewMode next)
    {
        if (editor is not { } own || own.Mode == next || !own.Modes.Contains(next)) return;
        var wasWriting = IsWriting;
        own.Detach();
        own.Turn(next);
        TakeDown();
        Settle();
        Look();
        if (wasWriting || next != ViewMode.Page) Write();
    }

    // 大纲

    /// <summary>放得下就占一栏，放不下点了才浮出来。</summary>
    private bool IsRoomy => body.ActualWidth >= 660;

    private void SettleSide(Editor own)
    {
        var isOut = hands.Memory.ShowsOutline && IsRoomy && own.Card.IsDoc && !hands.IsChatOut;
        if (isOut == side.Child is not null) return;
        beside?.Leave();
        beside = isOut ? new OutlineView(own, hands, () => { }) { Width = OutlineView.Wide } : null;
        side.Child = beside is null ? null : Make.Line("Auto,*", 0, Make.Upright(Use.Line), beside);
    }

    private void Outline()
    {
        if (editor is not { } own) return;
        if (IsRoomy || !own.Card.IsDoc || hands.IsChatOut)
        {
            hands.Run(Does.Outline);
            return;
        }
        var flyout = new Flyout { FlyoutPresenterStyle = Panels.Of(new Thickness(4), 320) };
        var view = new OutlineView(own, hands, flyout.Hide) { Width = 290, MaxHeight = 460 };
        flyout.Content = view;
        flyout.Closed += (_, _) => view.Leave();
        flyout.ShowAt(outline, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
    }

    // 跟着变

    private void Note()
    {
        if (model.Known(Id) is { } card) editor?.Note(card);
    }

    private static Visibility When(bool isOn) => isOn ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>存没存进去、锁没锁上、哪种看法，最上面那一排跟着变。写不了的时候，写用的按钮都收起来。</summary>
    private void Look()
    {
        var isLocked = editor?.IsLocked ?? model.Known(Id) is { } card && !model.CanWrite(card);
        (trouble.Visibility, locked.Visibility) = (When(editor?.Trouble is not null), When(isLocked));
        format.Visibility = When(hands.Memory.ShowsTopFormatBar && editor is not null && !isLocked && editor.Modes.Contains(ViewMode.Page));
        outline.Visibility = When(editor?.Card.IsDoc != false);
        // 还没选模型的，这里不添东西。
        ask.Visibility = When(model.Assistant?.Now is not null);
        if (editor is { } own) views.Look(own.Mode, own.Modes);
        if (editor?.Trouble is { } why) ToolTipService.SetToolTip(trouble.Named($"没存进去：{why.Message}"), why.Message);
        suggest?.Look();
        page?.Lock();
        // 锁上之前笔画已经存过了，再写也存不进去。
        if (isLocked && Pad is { } pad) body.Children.Remove(pad);
        Tell();
    }

    /// <summary>从搜索、待办、指到某一节的链接点进来的，翻到那一处。</summary>
    public void Reveal()
    {
        if (editor?.Arrive() == true) Write();
    }

    /// <summary>光标放回正文。对照的时候，回刚才在写的那一面。</summary>
    public void Write()
    {
        if (editor is null) return;
        if (code is not null && (page is null || editor.IsCoding)) code.Write();
        else page?.Write();
    }

    /// <summary>那一篇已经关了，这一页不能再用。</summary>
    public bool IsClosed => editor?.IsClosed == true;

    public bool IsWriting => page?.IsWriting == true || code?.IsWriting == true;

    /// <summary>键盘停在哪一面，快捷键照它算。</summary>
    public Reaches Reaches => code?.IsWriting == true ? Reaches.Code : page?.IsWriting == true ? Reaches.Text : Reaches.Anywhere;

    /// <summary>铺着手写。</summary>
    public bool IsInking => Pad is not null;

    /// <summary>退出键有别的用处：在写手写，光标旁边正列着能连哪一篇，源码里有几个光标、选着字。</summary>
    public bool IsHolding => IsInking || Reaches switch
    {
        Reaches.Text => editor!.Choices.Count > 0,
        Reaches.Code => editor!.Carets.All.Count > 1 || !editor.Carets.Ranges[0].IsEmpty,
        _ => false,
    };

    public void Find(bool isReplacing) => find?.Open(isReplacing);

    private bool isDim;

    /// <summary>专注：别的几段画淡。</summary>
    public bool IsDim
    {
        get => isDim;
        set
        {
            isDim = value;
            if (editor is not null) editor.IsDim = value;
        }
    }

    private void ShowLightbox(string target)
    {
        if (editor is not { } own) return;
        CloseLightbox(restoreFocus: false);
        var items = new List<LightboxView.Item>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in own.Sheet.Rows)
        {
            if (row.Look.Picture is not { Height: > 0 } pic || !seen.Add(pic.Target)) continue;
            if (own.Pictures.Find(pic.Target) is { Ink: null } sight) items.Add(new LightboxView.Item(pic.Target, pic.Label, sight));
        }
        if (items.Count == 0 && own.Pictures.Find(target) is { Ink: null } single) items.Add(new LightboxView.Item(target, "", single));
        if (items.Count == 0) return;
        var startIndex = Math.Max(0, items.FindIndex(it => it.Target == target));
        lightbox = new LightboxView(items, startIndex, () => CloseLightbox(restoreFocus: true));
        Grid.SetRowSpan(lightbox, 3);
        Grid.SetColumnSpan(lightbox, 2);
        Canvas.SetZIndex(lightbox, 50);
        body.Children.Add(lightbox);
    }

    private void CloseLightbox(bool restoreFocus)
    {
        if (lightbox is not { } active) return;
        lightbox = null;
        body.Children.Remove(active);
        if (restoreFocus) Write();
    }

    /// <summary>退出键：大图正开着先关掉；卡片正写着的先停下，已经出来的字留着；没在写的收起来。查找那一条开着就关上。</summary>
    public bool Escape()
    {
        if (lightbox is { } openPhoto) return body.After(openPhoto.Dismiss);
        if (card is { } own) return body.After(() =>
        {
            if (own.Errand.IsRunning) own.Errand.Stop();
            else Fold(own);
        });
        if (editor?.Finding.IsShown != true) return false;
        return body.After(() =>
        {
            editor?.Finding.Close();
            Write();
        });
    }

    /// <summary>写着的手写先放进文章里。没放成返回假，这时候别走，笔画还都在。</summary>
    public async Task<bool> PutInk() => Pad is not { } pad || await pad.Sheet.Save();

    /// <summary>标签关了，编辑器由 <see cref="AppModel.CloseTabs"/> 收，这里只管撤走。</summary>
    public void Leave()
    {
        CloseLightbox(restoreFocus: false);
        Unpin();
        TakeDown();
        Depart();
    }

    /// <summary>换样子、藏得太久了：这一页撤走，那一篇还开着，新的一页接过去。</summary>
    public Baton Detach()
    {
        var left = editor is null ? baton : new Baton(IsWriting, Pad?.Sheet, card is not null);
        if (editor is { IsClosed: false }) editor.Detach();
        Leave();
        return left;
    }

    private void Depart()
    {
        if (isLeft) return;
        isLeft = true;
        if (editor is null) return;
        model.Changed -= Note;
        if (model.Assistant is { } assistant) assistant.Changed -= Look;
        editor.Changed -= Look;
        find?.Leave();
        richBlocks?.Leave();
        beside?.Leave();
        offer?.Leave();
    }

    private async Task PrintNow(Editor now) => await Platform.Print(window, now.Card.Name, await WebPage.Of(now, Worn.Skin, Worn.Face));

    /// <summary>印在白纸上，夜里也用白天的颜色。</summary>
    public void Print()
    {
        if (editor is not { } now) return;
        _ = model.Attempt(() => PrintNow(now));
    }

    /// <summary>直接出 PDF 文件，不经打印框。</summary>
    public void ExportPdf()
    {
        if (editor is not { } now) return;
        _ = model.Attempt(async () =>
        {
            if (await Platform.PickSave(window, Path.GetFileNameWithoutExtension(now.Card.File) + ".pdf", ".pdf") is not { } file) return;
            var html = await WebPage.Of(now, Worn.Skin, Worn.Face);
            var headings = Markio.Text.Analysis.Analyze(now.Draft.Text).Headings
                .Select(h => new PdfOutlineHeading(h.Level, h.Title, 1))
                .ToList();
            await Platform.ExportPdf(window, html, file, now.Card.Name, headings);
            window.Say($"导出好了：{Path.GetFileName(file)}", "在资源管理器里显示", () => Platform.Reveal(file), isGood: true);
        });
    }

    public void SendMail()
    {
        if (editor is not { } now) return;
        var (cleanText, _) = Markio.Text.AccountBlocks.Strip(now.Draft.Text);
        _ = model.Attempt(() => Platform.SendMail(now.Card.Name, cleanText));
    }

    public void PastePlain()
    {
        if (code is not null && (page is null || editor?.IsCoding == true)) code.Paste();
        else page?.PastePlain();
    }

    public void InsertTable(int rows, int columns)
    {
        if (editor is not { IsLocked: false } own) return;
        own.InsertTable(rows, columns);
        Write();
    }

    public void OpenQueryBuilder()
    {
        if (editor is not { IsLocked: false } own || body.XamlRoot is not { } root) return;
        _ = model.Attempt(() => QueryBuilderDialog.Show(root, own, Write));
    }

    public void CopyAs(CopyFormat format)
    {
        if (editor is not { } own) return;
        var sel = own.Selected;
        var source = !sel.IsEmpty
            ? own.Draft.Text[sel.Start..sel.End]
            : Markio.Text.AccountBlocks.Strip(own.Draft.Text).Text;
        Copier.PutFormatted(format, source);
        hands.Good("复制好了");
    }
}
