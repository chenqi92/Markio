using Markio.Design;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.Text;
using Path = System.IO.Path;

namespace Markio.Ui;

/// <summary>开着的几篇排成一排，最左边是书架。</summary>
internal sealed partial class TabStrip : Grid
{
    public const double Tall = 35;

    private readonly AppModel model;
    private readonly Hands hands;
    private readonly StackPanel cells = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer scroll;
    private readonly Border home = new();
    private readonly Flat all;
    private readonly Rectangle slot;
    private readonly HashSet<Editor> heard = [];

    public TabStrip(AppModel model, Hands hands)
    {
        (this.model, this.hands) = (model, hands);
        (Height, Background) = (Tall, Worn.Brush(Use.Sunk));
        this.Named("标签页");
        scroll = new ScrollViewer { Content = cells, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalAlignment = HorizontalAlignment.Left };
        all = new Flat(SideRow.Arrow(true, Use.Ink2, 17), "全部标签", () => { }, hasTip: true) { Width = 34, Height = Tall, Visibility = Visibility.Collapsed, AllowFocusOnInteraction = false, CornerRadius = default };
        all.Click += (_, _) => Menus.Of([.. model.Tabs.List.Select(tab => Menus.Toggle(model.Tabs.Hint(tab) is { } folder ? $"{tab.Name}（{folder}）" : tab.Name, tab.Id == model.Doc, () => model.Turn(tab.Id)))]).ShowAt(all);
        slot = new Rectangle { Width = 2, Fill = Worn.Brush(Use.Accent), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var line = Make.Hairline();
        line.VerticalAlignment = VerticalAlignment.Bottom;
        foreach (var width in (GridLength[])[GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto]) ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        SetColumnSpan(line, 3);
        SetColumn(scroll, 1);
        SetColumn(slot, 1);
        SetColumn(all, 2);
        foreach (var one in (UIElement[])[line, home, scroll, slot, all]) Children.Add(one);
        // 平常的滚轮也横着滚。
        scroll.PointerWheelChanged += (_, args) =>
        {
            scroll.ChangeView(scroll.HorizontalOffset - args.GetCurrentPoint(this).Properties.MouseWheelDelta * 0.6, null, null, true);
            args.Handled = true;
        };
        scroll.SizeChanged += (_, _) => Tighten();
        cells.SizeChanged += (_, _) => Tighten();
        SizeChanged += (_, _) => Tighten();
        model.Tabs.Changed += Build;
        model.Moved += Turned;
        Build();
    }

    public void Leave()
    {
        model.Tabs.Changed -= Build;
        model.Moved -= Turned;
        foreach (var editor in heard) editor.Changed -= Look;
        heard.Clear();
    }

    private void Tighten() => all.Visibility = scroll.ScrollableWidth > 1 ? Visibility.Visible : Visibility.Collapsed;

    private void Turned()
    {
        Build();
        if (cells.Children.OfType<TabCell>().FirstOrDefault(cell => cell.Id == model.Doc) is not { } on) return;
        // 摆好了才知道在哪里。
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!on.IsLoaded) return;
            var left = on.TransformToVisual(cells).TransformPoint(default).X;
            if (left < scroll.HorizontalOffset) Motion.ChangeView(scroll, left, null);
            else if (left + on.ActualWidth > scroll.HorizontalOffset + scroll.ViewportWidth) Motion.ChangeView(scroll, left + on.ActualWidth - scroll.ViewportWidth, null);
        });
    }

    private void Build()
    {
        var isHome = model.Doc is null;
        home.Child = new Flat(Make.Icon(Glyph.Shelf, 19, isHome ? Use.Ink : Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center), "书架", () => hands.Go(Section.Shelf.It), hasTip: true)
        { Width = 44, Height = Tall, CornerRadius = default, AllowFocusOnInteraction = false, Background = Worn.Brush(isHome ? Worn.Look[Use.Page] : Tone.White.Faded(0)), BorderBrush = Worn.Brush(Use.Line) }
            .With(it => AutomationProperties.SetItemStatus(it, isHome ? "正在看" : ""));
        var old = cells.Children.OfType<TabCell>().ToDictionary(cell => cell.Id);
        var now = model.Tabs.List.Select(tab => old.TryGetValue(tab.Id, out var cell) ? cell : new TabCell(this, model, hands, tab.Id)).ToList();
        if (!cells.Children.SequenceEqual(now))
        {
            cells.Children.Clear();
            foreach (var cell in now) cells.Children.Add(cell);
        }
        Look();
    }

    /// <summary>名字、存没存、是不是正看着的，每一个自己看一遍。</summary>
    private void Look()
    {
        foreach (var gone in heard.Where(it => it.IsClosed).ToList())
        {
            gone.Changed -= Look;
            heard.Remove(gone);
        }
        foreach (var editor in model.Editors) if (heard.Add(editor)) editor.Changed += Look;
        foreach (var cell in cells.Children.OfType<TabCell>()) cell.Look();
    }

    // 拖着换位置

    /// <summary>拖到了哪里，在要放的地方画一条线。返回放下是第几个。</summary>
    internal int Aim(TabCell cell, double x)
    {
        var (at, left) = (0, 0.0);
        foreach (var other in cells.Children.OfType<TabCell>().Where(it => it != cell))
        {
            var from = other.TransformToVisual(cells).TransformPoint(default).X;
            if (x < from + other.ActualWidth / 2) break;
            (at, left) = (at + 1, from + other.ActualWidth);
        }
        (slot.Visibility, slot.Margin) = (Visibility.Visible, new Thickness(Math.Max(0, left - scroll.HorizontalOffset - 1), 4, 0, 4));
        return at;
    }

    internal void Settle(TabCell cell, int? goal)
    {
        slot.Visibility = Visibility.Collapsed;
        if (goal is { } at) model.Tabs.Move(cell.Id, at);
    }

    internal double At(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args) => args.GetCurrentPoint(cells).Position.X;
}

/// <summary>一个标签。没存进去的是出错的记号，没存的是一个点；鼠标放上去、或者正看着的，是叉。</summary>
internal sealed partial class TabCell : Grid
{
    private readonly TabStrip strip;
    private readonly AppModel model;
    private readonly Hands hands;
    private readonly Border ground = new(), hover = new() { Background = Worn.Brush(Use.Ink), Opacity = 0, IsHitTestVisible = false }, mark = new() { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
    private readonly Rectangle edge = Make.Upright(Use.Line);
    private readonly ContentControl face = new() { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TranslateTransform slide = new();
    private object? shown;
    private bool isOver, isHeld, isDragged, isMiddle;
    private double start;
    private long pressed;
    private int goal;

    public DocId Id { get; }

    public TabCell(TabStrip strip, AppModel model, Hands hands, DocId id)
    {
        (this.strip, this.model, this.hands, Id) = (strip, model, hands, id);
        (Height, MinWidth, MaxWidth, RenderTransform) = (TabStrip.Tall, 96, 240, slide);
        var line = Make.Line("*,Auto", 4, face, mark);
        line.Padding = new Thickness(13, 0, 6, 0);
        ground.Child = line;
        edge.HorizontalAlignment = HorizontalAlignment.Right;
        Children.Add(ground);
        Children.Add(hover);
        Children.Add(edge);
        AutomationProperties.SetAutomationControlType(this, Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.TabItem);
        PointerEntered += (_, _) => Over(true);
        PointerExited += (_, _) => Over(false);
        PointerPressed += Down;
        PointerMoved += Drag;
        PointerReleased += Up;
        PointerCaptureLost += (_, _) => Finish(isDone: false);
        Menus.Context(this, Menu);
    }

    private Tab? Own => model.Tabs[Id];

    private void Over(bool now)
    {
        isOver = now;
        Look();
    }

    public void Look()
    {
        if (Own is not { } tab) return;
        var editor = model.EditorOf(Id);
        var (isOn, hint) = (model.Doc == Id, model.Tabs.Hint(tab));
        var now = (tab, isOn, hint, isOver, editor?.Trouble is not null, editor is { IsSaved: false }, Worn.Look);
        if (now.Equals(shown)) return;
        shown = now;
        hover.Background = Worn.Brush(Use.Ink);
        Motion.ToOpacity(hover, isOver && !isOn ? 0.05 : 0, Motion.HoverMs);
        ground.Background = Worn.Brush(isOn ? Worn.Look[Use.Page] : Tone.White.Faded(0));
        edge.Margin = isOn ? default : new Thickness(0, 9, 0, 9);
        var name = Make.Words(tab.Name, Voice.Ui, 13, isOn ? 600 : 400, isOn ? Use.Ink : Use.Ink2);
        name.FontStyle = tab.IsPassing ? FontStyle.Italic : FontStyle.Normal;
        face.Content = Make.Line("Auto,*,Auto", 5, tab.IsPinned ? Make.Icon(Glyph.Pin, 13, Use.Ink3) : null, name, hint is null ? null : Make.Words(hint, Voice.Ui, 11.5, use: Use.Ink3).With(it => it.MaxWidth = 90));
        var isWaiting = now.Item6;
        mark.Child = isOver || isOn && !isWaiting && !now.Item5
            ? Flat.Icon(Glyph.Close, "关掉", () => _ = hands.Close([Id]), 14).With(it => (it.Width, it.Height, it.CornerRadius) = (20, 20, new CornerRadius(5)))
            : now.Item5 ? Make.Icon(Glyph.Trouble, 15, Use.Bad)
            : isWaiting ? new Ellipse { Width = 7, Height = 7, Fill = Worn.Brush(Use.Ink2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null;
        this.Named($"{tab.Name}{(isWaiting ? "，还没存" : "")}{(now.Item5 ? "，没存进去" : "")}");
        AutomationProperties.SetItemStatus(this, isOn ? "正在看" : "");
        ToolTipService.SetToolTip(this, tab.IsLoose ? tab.Path : $"{model.PlaceOf(tab.Place)?.Name}/{tab.Path}");
    }

    // 点、中键、拖

    private void Down(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(this);
        isMiddle = point.Properties.IsMiddleButtonPressed;
        if (!isMiddle && !point.Properties.IsLeftButtonPressed) return;
        (isHeld, isDragged, start) = (CapturePointer(args.Pointer), false, strip.At(args));
        // 按下去就换过去，不等松手。点两下是固定住。
        var now = Environment.TickCount64;
        if (!isMiddle && now - pressed < 450) model.Tabs.Keep(Id);
        pressed = now;
        if (!isMiddle) model.Turn(Id);
        args.Handled = true;
    }

    private void Drag(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        if (!isHeld || isMiddle) return;
        var x = strip.At(args);
        if (!isDragged && Math.Abs(x - start) < 7) return;
        isDragged = true;
        (slide.X, Opacity) = (x - start, 0.6);
        goal = strip.Aim(this, x);
    }

    private void Up(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        var isIn = args.GetCurrentPoint(this).Position is var at && at.X >= 0 && at.X <= ActualWidth && at.Y >= 0 && at.Y <= ActualHeight;
        if (isMiddle && isHeld && isIn) _ = hands.Close([Id]);
        Finish(isDone: true);
        ReleasePointerCapture(args.Pointer);
    }

    private void Finish(bool isDone)
    {
        if (!isHeld) return;
        (isHeld, slide.X, Opacity) = (false, 0, 1);
        if (isDragged) strip.Settle(this, isDone ? goal : null);
        isDragged = false;
    }

    private MenuFlyout? Menu()
    {
        if (Own is not { } tab) return null;
        MenuFlyoutItem Some(string name, Tabs.Others which) => Menus.Item(name, null, () => _ = hands.Close(model.Tabs.Ids(which, Id))).With(it => it.IsEnabled = model.Tabs.Ids(which, Id).Count > 0);
        var own = new Where(tab.Place, tab.Path);
        var isWords = FileNode.KindOf(tab.Path) != FileKind.Picture;
        var card = model.Card(Id);
        var isStarred = !tab.IsLoose && model.IsStarred(own);
        return Menus.Of(
            Menus.Item("关掉", Glyph.Close, () => _ = hands.Close([Id]), keys: Acts.One(Does.CloseTab).Label),
            Some("关掉别的", Tabs.Others.Rest), Some("关掉左边的", Tabs.Others.Left), Some("关掉右边的", Tabs.Others.Right),
            Menus.Item("关掉没改过的", null, () => _ = hands.Close([.. model.Tabs.Ids(Tabs.Others.All).Where(id => model.EditorOf(id)?.Draft.CanUndo != true)])),
            Some("全部关掉", Tabs.Others.All),
            Menus.Split(),
            Menus.Item(tab.IsPinned ? "不再固定" : "固定在最前", Glyph.Pin, () => model.Tabs.Pin(Id, !tab.IsPinned)),
            Menus.Item("在新窗口打开", Glyph.Window, () => hands.Apart(Id)),
            Menus.Split(),
            !tab.IsLoose ? Menus.Item(isStarred ? "不再收藏" : "收藏", Glyph.Star, () => _ = model.Star(own, !isStarred)) : null,
            !tab.IsLoose && card is { IsDoc: true } && model.CanWrite(tab.Place)
                ? Menus.Item(card.IsPinned ? "取消置顶" : "钉在最前", Glyph.Pin, () => _ = model.ToggleDocPin(card))
                : null,
            !tab.IsLoose && card is { IsDoc: true } ? Menus.Item("复制链接", Glyph.Link, () => Copier.Put(hands.LinkTo(own))) : null,
            !tab.IsLoose && card is { IsDoc: true } && model.ServerSiteOf(tab.Place) is not null
                ? Menus.Item("公开到网站…", Glyph.Globe, () => _ = model.Attempt(() => ServerNotePublishDialog.Show(hands.Window, hands.Root, model, Id)))
                : null,
            card is { IsDoc: true }
                ? Menus.Item("这一篇附近的关系图…", Glyph.Diagram, () => _ = model.Attempt(() => NoteGraphDialog.Show(hands.Root, model, Id)))
                : null,
            tab.IsLoose ? null : Menus.Item("在树里显示", Glyph.Outline, () =>
            {
                hands.Run(Does.Files);
                model.Side.Tree.Expose(own.Above!);
                model.Side.Tree.Reveal(own);
            }),
            !tab.IsLoose && model.CanWrite(tab.Place) ? Menus.Item("改名", Glyph.Edit, () =>
            {
                hands.Run(Does.Files);
                model.StartRenaming(own);
            }) : null,
            !tab.IsLoose && isWords ? Menus.Item("以前的版本", Glyph.History, () => _ = hands.History(own)) : null,
            Menus.Item("复制路径", null, () => _ = hands.CopyPath(Id)),
            Menus.Item("在资源管理器里显示", Glyph.Folder, () => _ = hands.Reveal(Id)),
            isWords && card is not null ? Menus.Item("带走一份…", Glyph.Share, () => _ = model.Attempt(() => hands.HandOff([Id]))) : null);
    }
}
