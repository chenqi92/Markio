using Markio.Design;
using Markio.Ui.Chat;
using Markio.Ui.Editing;
using Markio.Ui.Side;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Markio.Ui;

/// <summary>整个窗口：左边侧栏，右边从上到下是一排按钮、一排标签、正文、最底下一条。窗口窄了，侧栏盖上来。</summary>
internal sealed partial class Desk : Grid
{
    /// <summary>刚看过的几篇留着不拆，换回去马上就在。再多就太占内存。</summary>
    private const int MostViews = 6;

    private readonly MainWindow window;
    private readonly AppModel model;
    private readonly IMemory memory;
    private readonly Hands hands;
    private readonly TabStrip tabs;
    private readonly StatusBar status;
    private readonly Border top = new() { Height = Bar.Tall }, veil;
    private readonly Grid main = new(), middle = new();
    private readonly Seam seam;
    private readonly TranslateTransform slide = new();

    /// <summary>开着的几篇各自的一页，最近看的在后面。</summary>
    private readonly List<EditorView> views = [];
    private IPane? pane;
    private object? shown;
    private EditorView.Baton baton;
    private QuickBox? quick;
    private bool isRoomy = true, isDrawn, isFocusing;

    public SideBar Side { get; }

    /// <summary>正看着的那一篇。</summary>
    public EditorView? View { get; private set; }

    /// <param name="baton">换样子时，上一张桌子交过来的。</param>
    public Desk(MainWindow window, AppModel model, IMemory memory, AddPlace adder, EditorView.Baton baton)
    {
        (this.window, this.model, this.memory, this.baton, wasWriting) = (window, model, memory, baton, baton.IsWriting);
        hands = new Hands(window, model, memory, adder, this);
        Side = new SideBar(model, hands) { HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = slide };
        (tabs, status) = (new TabStrip(model, hands), new StatusBar(model, hands));
        veil = new Border { Background = Worn.Brush(Tone.Black.Faded(0.32)), Visibility = Visibility.Collapsed };
        veil.Tapped += (_, _) => ShowSide(false);
        seam = new Seam(this, x => model.Side.Resize(x), () => model.Side.Resize(260), Use.SideLine) { HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var high in (GridLength[])[GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto]) main.RowDefinitions.Add(new RowDefinition { Height = high });
        foreach (var (one, row) in (IEnumerable<(FrameworkElement, int)>)[(top, 0), (tabs, 1), (middle, 2), (status, 3)])
        {
            SetRow(one, row);
            main.Children.Add(one);
        }
        middle.Background = Worn.Brush(Use.Page);
        middle.Children.Add(rest);
        middle.ColumnDefinitions.Add(new ColumnDefinition());
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        middle.SizeChanged += (_, _) => SettleChat();
        top.Background = Worn.Brush(Use.Bar);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        SetColumn(main, 1);
        Children.Add(main);
        foreach (var one in (FrameworkElement[])[veil, Side, seam])
        {
            SetColumnSpan(one, 2);
            Children.Add(one);
        }
        model.Moved += Moved;
        model.Side.Changed += Settle;
        model.Tabs.Changed += PruneRest;
        if (model.Chat is { } chat) chat.Changed += SettleChat;
        SizeChanged += (_, _) => Settle();
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, args) => Down(args)), false);
        AddHandler(PreviewKeyUpEvent, new KeyEventHandler((_, args) => Up(args.Key)), true);
        GotFocus += (_, args) =>
        {
            if (args.OriginalSource is TextBox or RichEditBox or TreePane) home = (Control)args.OriginalSource;
        };
        Menus.Closed += Return;
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) => Click(args)), true);
        Drops();
        Moved();
    }

    /// <summary>撤走。开着的几篇由 <see cref="AppModel.Quit"/> 存好。</summary>
    public void Leave() => Detach();

    /// <summary>换样子：桌子撤走，开着的几篇还开着，新的一张接过去。</summary>
    public EditorView.Baton Detach()
    {
        var left = View?.Detach() ?? default;
        // 卡片上的事不归哪一页，由 ChatState 留着，新的一页再接过去。
        foreach (var view in views.Where(it => it != View)) view.Detach();
        views.Clear();
        model.Moved -= Moved;
        model.Side.Changed -= Settle;
        model.Tabs.Changed -= PruneRest;
        if (model.Chat is { } chat) chat.Changed -= SettleChat;
        panel?.Leave();
        Menus.Closed -= Return;
        Side.Leave();
        tabs.Leave();
        status.Leave();
        pane?.Leave();
        (pane, View) = (null, null);
        return left;
    }

    public bool IsWriting => View?.IsWriting == true;

    /// <summary>光标放回纸上。</summary>
    public void Write() => View?.Write();

    /// <summary>写着的手写先放进文章里，没放成返回假。</summary>
    /// <param name="of">只管这几篇，不说就是全部。</param>
    public async Task<bool> PutInk(IReadOnlyCollection<DocId>? of = null)
    {
        foreach (var view in views.Where(it => of?.Contains(it.Id) != false).ToList()) if (!await view.PutInk()) return false;
        return true;
    }

    /// <summary>键盘最后停在哪里：正文、树、查找框。</summary>
    private Control? home;

    /// <summary>换样子之前光标在正文里。对话框开着的时候换的，要等它关了才放得回去。</summary>
    private readonly bool wasWriting;

    /// <summary>对话框多半是从菜单里开的，菜单早没了，系统不知道键盘该还给谁。</summary>
    private void Return() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not (null or Button)) return;
        if (home is { IsLoaded: true } last) last.Focus(FocusState.Programmatic);
        else if (home is null && wasWriting) Write();
    });

    public void Say(string words, string? act = null, Action? run = null) => window.Say(words, act, run);

    // 主区里是什么

    private void Moved()
    {
        // 去看哪一篇、跳到哪一段，盖着正文的面板让开，不然做了什么都看不见。
        if (!isAbreast) isCovering = false;
        Show();
        model.FollowTab();
        Settle();
    }

    /// <summary>标签关掉了的，那一页也不留。不然马上又恢复它，拿出来的是已经关了的那一页。</summary>
    private void Prune()
    {
        foreach (var gone in views.Where(it => it.IsClosed || model.Tabs[it.Id] is null).ToList())
        {
            views.Remove(gone);
            middle.Children.Remove(gone.Body);
            gone.Leave();
            if (gone != View) continue;
            (View, shown) = (null, null);
        }
    }

    /// <summary>关的不是正看着的，主区不用换，藏着的那几页也要收。正看着的等换过去再收。</summary>
    private void PruneRest()
    {
        if (View is null || model.Tabs[View.Id] is not null) Prune();
    }

    private void Show()
    {
        Prune();
        object now = model.Doc is { } id ? id : model.Section;
        if (Equals(now, shown))
        {
            View?.Reveal();
            return;
        }
        shown = now;
        // 从树里点来的，键盘还留在树里，接着按上下键；换标签、关标签的，直接就能写。
        var isStaying = IsIn(Side) || quick is not null;
        if (View is not null) View.Body.Visibility = Visibility.Collapsed;
        View = null;
        if (pane is not null)
        {
            pane.Leave();
            middle.Children.Remove(pane.Body);
            pane = null;
        }
        if (model.Doc is not { } doc) Open(model.Section switch
        {
            Section.Bin => new BinView(model),
            Section.OfBook or Section.OfPlace or Section.OfTag or Section.All => new DocList(model, model.Section, hands.Adder),
            _ => new ShelfView(model, hands.Adder),
        });
        else if (model.Known(doc) is { } card && FileNode.KindOf(card.File) == FileKind.Picture) Open(new PictureView(model, hands, card));
        else Open(doc, isWriting: !isStaying);
    }

    /// <summary>键盘在这一块里面。</summary>
    private bool IsIn(DependencyObject part)
    {
        for (var at = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null; at is not null; at = VisualTreeHelper.GetParent(at)) if (at == part) return true;
        return false;
    }

    private void Open(IPane next)
    {
        pane = next;
        middle.Children.Add(next.Body);
        Appear(next.Body);
        top.Child = next.Bar;
        if (!IsIn(Side)) rest.Focus(FocusState.Programmatic);
    }

    /// <summary>键盘停在侧栏里的先离开，下一篇读出来就能写。</summary>
    public void Rest()
    {
        if (IsIn(Side)) rest.Focus(FocusState.Programmatic);
    }

    /// <summary>主区里没有能写的地方时，键盘停在这里，快捷键照样管用，也不会跳去选中哪个按钮。</summary>
    private readonly ContentControl rest = new() { Width = 0, Height = 0, IsTabStop = true, UseSystemFocusVisuals = false };

    /// <param name="isWriting">键盘跟过来，读出来就能写。</param>
    private void Open(DocId doc, bool isWriting)
    {
        var view = views.Find(it => it.Id == doc);
        var isOld = view is not null;
        if (view is null)
        {
            view = new EditorView(window, model, hands, doc, baton with { IsWriting = baton.IsWriting || isWriting });
            view.Moved += status.Turned;
            middle.Children.Add(view.Body);
        }
        else
        {
            views.Remove(view);
            view.Body.Visibility = Visibility.Visible;
            view.Settle();
        }
        baton = default;
        view.IsDim = isFocusing;
        views.Add(view);
        View = view;
        top.Child = view.Bar;
        view.Reveal();
        if (isOld && isWriting) view.Write();
        // 藏得最久的拆掉，那一篇的字和撤销还在。
        while (views.Count > MostViews)
        {
            var old = views[0];
            views.RemoveAt(0);
            middle.Children.Remove(old.Body);
            old.Detach();
        }
    }

    /// <summary>换一页的时候，内容轻轻浮上来。系统里关了动画就不动。</summary>
    private static void Appear(UIElement child)
    {
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var story = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(160)) };
        Storyboard.SetTarget(fade, child);
        Storyboard.SetTargetProperty(fade, "Opacity");
        story.Children.Add(fade);
        story.Begin();
    }

    // 侧栏

    /// <summary>侧栏看得见：并排着的，或者盖上来的。</summary>
    public bool IsSideOut => isRoomy ? model.Side.IsShown && !isFocusing : isDrawn;

    public void ShowSide(bool isOut)
    {
        if (isOut == IsSideOut) return;
        if (isOut) IsFocusing = false;
        if (!isRoomy) isDrawn = isOut;
        else if (isOut != model.Side.IsShown) model.Side.Toggle();
        Settle();
    }

    /// <summary>窄的时候挑好了一篇，盖上来的侧栏让开。</summary>
    public void Tuck()
    {
        if (!isRoomy && isDrawn) ShowSide(false);
    }

    /// <summary>只剩正文：侧栏、标签、底下那一条都收起来。</summary>
    public bool IsFocusing
    {
        get => isFocusing;
        set
        {
            if (isFocusing == value) return;
            isFocusing = value;
            if (View is not null) View.IsDim = value;
            Settle();
        }
    }

    /// <summary>照窗口多宽，摆侧栏和最上面那一排。</summary>
    public void Settle()
    {
        if (ActualWidth <= 0) return;
        var wasRoomy = isRoomy;
        isRoomy = ActualWidth >= 820;
        // 从宽变窄，侧栏先收起来，不盖住正看着的。
        if (wasRoomy && !isRoomy) isDrawn = false;
        var (isOut, wide) = (IsSideOut, Math.Min(model.Side.Width, ActualWidth - 56));
        Side.Width = wide;
        (Side.Visibility, veil.Visibility) = (isOut ? Visibility.Visible : Visibility.Collapsed, isOut && !isRoomy ? Visibility.Visible : Visibility.Collapsed);
        (seam.Visibility, seam.Margin) = (isOut && isRoomy ? Visibility.Visible : Visibility.Collapsed, new Thickness(wide - Seam.Wide / 2, 0, 0, 0));
        ColumnDefinitions[0].Width = new GridLength(isOut && isRoomy ? wide : 0);
        tabs.Visibility = status.Visibility = isFocusing ? Visibility.Collapsed : Visibility.Visible;
        SettleChat();
        // 侧栏收着，开它的按钮、新建都到最上面来。
        var isBare = !isOut || !isRoomy;
        List<UIElement> before = [];
        if (isBare) before.Add(Flat.Icon(Glyph.Menu, Acts.One(Does.Side).Tip, () => ShowSide(true)));
        if (View is null && model.Section is not (Section.Shelf or Section.Search or Section.Todos)) before.Add(Flat.Icon(Glyph.Back, "回书架", () => hands.Go(Section.Shelf.It)));
        if (isBare && View is not null) before.Add(Flat.Icon(Glyph.Add, Acts.One(Does.NewDoc).Tip, () => hands.Run(Does.NewDoc)));
        (View?.Bar ?? pane?.Bar)?.Fit(before);
    }

    public void Resize(double zoom)
    {
        if (Math.Abs(memory.Zoom - zoom) < 0.001) return;
        memory.Zoom = zoom;
        View?.Settle();
        status.Look();
    }

    // 面板：和大纲换着用右边那一栏，窄的时候盖住整个主区

    private ChatPane? panel;
    private Seam? edge;
    private bool isAbreast = true, isCovering;

    /// <summary>面板看得见。</summary>
    public bool IsChatOut => model.Chat?.IsShown == true && (isAbreast || isCovering) && !isFocusing;

    /// <summary>快捷键：没开就打开；开着、光标不在里面就过去；在里面就收起来。</summary>
    public void TurnChat()
    {
        var isOut = !IsChatOut || panel is not null && !IsIn(panel);
        Over(() =>
        {
            if (isOut && IsChatOut) panel?.Enter();
            else ShowChat(isOut);
        });
    }

    /// <summary>
    /// 要把键盘交到别的框里去的按键：先停在不能写字的地方，等这一下走完再过去。
    /// 不然同一下按键会落进刚到的那个框，选着的字就没了。
    /// </summary>
    private void Over(Action act)
    {
        rest.Focus(FocusState.Programmatic);
        this.After(act);
    }

    public void ShowChat(bool isOut)
    {
        if (model.Chat is not { } chat || isOut == IsChatOut) return;
        if (isOut) IsFocusing = false;
        isCovering = isOut;
        chat.Show(isOut);
        SettleChat();
        View?.Settle();
        if (isOut) panel?.Enter();
        else View?.Write();
    }

    /// <summary>窄的时候盖着正文的先让开，那边要用。</summary>
    public void Uncover()
    {
        if (IsChatOut && !isAbreast) ShowChat(false);
    }

    private void SettleChat()
    {
        if (model.Chat is not { } chat || middle.ActualWidth < 1) return;
        var was = isAbreast;
        isAbreast = middle.ActualWidth - chat.Width >= 400;
        // 从宽变窄，面板先收起来，不盖住正看着的。
        if (was && !isAbreast) isCovering = false;
        var isOut = IsChatOut;
        Bury(isOut && !isAbreast);
        if (isOut && panel is null)
        {
            panel = new ChatPane(model, hands, chat, () => ShowChat(false));
            edge = new Seam(middle, x => chat.Resize(middle.ActualWidth - x), () => chat.Resize(360)) { HorizontalAlignment = HorizontalAlignment.Left };
            // 后来打开的几页在它下面。
            Canvas.SetZIndex(panel, 5);
            Canvas.SetZIndex(edge, 6);
            middle.Children.Add(panel);
            middle.Children.Add(edge);
        }
        else if (!isOut && panel is not null)
        {
            // 正在里面打字的，拿走之前先把键盘接回来，不然它会跳到左上角的按钮上去。
            var wasIn = IsIn(panel);
            if (wasIn) rest.Focus(FocusState.Programmatic);
            panel.Leave();
            middle.Children.Remove(panel);
            middle.Children.Remove(edge);
            (panel, edge) = (null, null);
            if (wasIn) View?.Write();
            View?.Settle();
        }
        middle.ColumnDefinitions[1].Width = new GridLength(isOut && isAbreast ? chat.Width : 0);
        if (panel is null || edge is null) return;
        SetColumn(panel, isAbreast ? 1 : 0);
        SetColumnSpan(panel, isAbreast ? 1 : 2);
        SetColumn(edge, 1);
        edge.Margin = new Thickness(-Seam.Wide / 2, 0, 0, 0);
        edge.Visibility = isAbreast ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 面板盖满的时候，底下那一篇整个藏起来：读屏、键盘都走不进看不见的正文里。和换标签一样，回来还是原样。
    /// </summary>
    private void Bury(bool isBuried)
    {
        if ((View?.Body ?? pane?.Body) is not { } body || body.Visibility == (isBuried ? Visibility.Collapsed : Visibility.Visible)) return;
        body.Visibility = isBuried ? Visibility.Collapsed : Visibility.Visible;
        if (!isBuried) View?.Settle();
    }

    // 快速打开

    public void Ask(string first)
    {
        Close();
        // 框摆出来之前就开始打的字，不能写进正文里去。
        rest.Focus(FocusState.Programmatic);
        quick = new QuickBox(model, hands, first, Close);
        SetColumnSpan(quick, 2);
        Children.Add(quick);
    }

    private void Close()
    {
        if (quick is null) return;
        Children.Remove(quick);
        quick = null;
        View?.Write();
    }

    // 键盘

    private readonly Holding holding = new();

    private static bool IsHeld(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>快捷键都从这里过，先于正在写的那个框。菜单上写的是同一张表。</summary>
    private void Down(KeyRoutedEventArgs args)
    {
        // 正拼着字的，都是输入法的。
        if (model.EditorOf(model.Doc)?.IsComposing == true) return;
        if (args.Key == VirtualKey.Enter && holding.Drops(args.KeyStatus.WasKeyDown, args.OriginalSource))
        {
            args.Handled = true;
            return;
        }
        var held = (IsHeld(VirtualKey.Control) ? Held.Ctrl : 0) | (IsHeld(VirtualKey.Shift) ? Held.Shift : 0) | (IsHeld(VirtualKey.Menu) ? Held.Alt : 0);
        if (args.Key == VirtualKey.Escape && held == Held.None && quick is null)
        {
            if (panel is not null && IsIn(panel))
            {
                // 正说着的停下；没说着的，光标回正文。窄的时候面板盖着正文，也收起来。
                args.Handled = true;
                if (panel.Escape()) return;
                Over(() =>
                {
                    Uncover();
                    View?.Write();
                });
                return;
            }
            // 几个光标、选着的字、列出来的链接、写着的手写，由它们自己先收。
            if (View is not { IsHolding: false } view) return;
            if (view.Escape()) args.Handled = true;
            else if (IsFocusing) (IsFocusing, args.Handled) = (false, true);
            return;
        }
        // 写手写的时候，撤销、重做是那张纸的。
        if (View?.IsInking == true && args.Key is VirtualKey.Z or VirtualKey.Y) return;
        if (Acts.Of(new Chord((int)args.Key, held), View?.Reaches ?? Reaches.Anywhere) is not { } act) return;
        // F2 在树里是改名，在正文里是下一个书签。
        if (!act.Can(model) && act.Reaches != Reaches.Anywhere) return;
        args.Handled = true;
        if (quick is not null && act.Does is not (Does.Quick or Does.Commands)) Close();
        // 开关面板的自己会等。
        if (act.Does is Does.Find or Does.Replace or Does.FindAll or Does.ReplaceAll) Over(() => hands.Run(act));
        else hands.Run(act);
    }

    /// <summary>松开 Ctrl，换到的这一个标签算定下来。</summary>
    private void Up(VirtualKey key)
    {
        if (key == VirtualKey.Enter) holding.Rest();
        if (key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl && model.Tabs.IsCycling) model.Settle();
    }

    /// <summary>鼠标侧面的两个键是后退、前进。</summary>
    private void Click(PointerRoutedEventArgs args)
    {
        var with = args.GetCurrentPoint(this).Properties;
        if (with.IsXButton1Pressed) hands.Run(Does.Back);
        else if (with.IsXButton2Pressed) hands.Run(Does.Ahead);
    }

    // 拖进来的文件，放在哪里都是打开

    private void Drops()
    {
        AllowDrop = true;
        DragOver += (_, args) =>
        {
            if (args.DataView.Contains(StandardDataFormats.StorageItems)) args.AcceptedOperation = DataPackageOperation.Copy;
        };
        Drop += (_, args) =>
        {
            if (args.Handled || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var wait = args.GetDeferral();
            _ = model.Attempt(async () =>
            {
                try
                {
                    foreach (var item in await args.DataView.GetStorageItemsAsync()) if (item.Path.Length > 0) await model.Open(item.Path);
                }
                finally
                {
                    wait.Complete();
                }
            });
        };
    }
}
