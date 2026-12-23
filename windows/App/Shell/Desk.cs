using Markio.Design;
using Markio.Ui.Editing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;

namespace Markio.Ui;

/// <summary>整个窗口：侧栏、列表、正文。放得下就并排；放不下，侧栏盖上来，正文和列表一次看一样。</summary>
internal sealed partial class Desk : Grid
{
    private readonly MainWindow window;
    private readonly AppModel model;
    private readonly IMemory memory;
    private readonly AddPlace adder;
    private readonly Sidebar side;
    private readonly Border middle = new(), page = new(), veil;
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle rule = Make.Upright(Use.Line);
    private readonly TranslateTransform slide = new();
    private IPane? list;
    private EditorView? editor;
    private Section? shown;
    private EditorView.Baton baton;
    private bool isRoomy, isSideOpen, isSplit;

    /// <param name="baton">换样子时，上一张桌子交过来的。</param>
    public Desk(MainWindow window, AppModel model, IMemory memory, AddPlace adder, EditorView.Baton baton)
    {
        (this.window, this.model, this.memory, this.adder, this.baton) = (window, model, memory, adder, baton);
        side = new Sidebar(model, adder, Go, window.OpenSettings) { Width = Sidebar.Wide, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = slide };
        veil = new Border { Background = Worn.Brush(Tone.Black.Faded(0.32)), Visibility = Visibility.Collapsed };
        veil.Tapped += (_, _) => ShowSide(false);
        page.Background = Worn.Brush(Use.Page);
        for (var at = 0; at < 4; at++) ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var (element, column) in (IEnumerable<(FrameworkElement, int)>)[(middle, 1), (rule, 2), (page, 3)])
        {
            SetColumn(element, column);
            Children.Add(element);
        }
        foreach (var element in (FrameworkElement[])[veil, side])
        {
            SetColumnSpan(element, 4);
            Children.Add(element);
        }
        isSideOpen = memory.ShowsSide;
        model.Moved += Moved;
        model.Changed += First;
        SizeChanged += (_, _) => Fit();
        Keys();
        Moved();
    }

    /// <summary>撤走，正写着的那一篇也关上。</summary>
    public void Leave()
    {
        editor?.Leave();
        Depart();
    }

    /// <summary>换样子：桌子撤走，正写着的那一篇还开着，交给新的一张。</summary>
    public EditorView.Baton Detach()
    {
        var left = editor?.Detach() ?? default;
        Depart();
        return left;
    }

    private void Depart()
    {
        model.Moved -= Moved;
        model.Changed -= First;
        side.Leave();
        list?.Leave();
        (list, editor) = (null, null);
    }

    public void Save() => editor?.Save();

    public bool IsWriting => editor?.IsWriting == true;

    /// <summary>光标放回纸上。</summary>
    public void Write() => editor?.Write();

    /// <summary>写着的手写先放进文章里，没放成返回假。</summary>
    public Task<bool> PutInk() => editor?.PutInk() ?? Task.FromResult(true);

    private void Keys()
    {
        const VirtualKeyModifiers ctrl = VirtualKeyModifiers.Control, shift = VirtualKeyModifiers.Shift, alt = VirtualKeyModifiers.Menu;
        void On(VirtualKey key, VirtualKeyModifiers with, Action act) => KeyboardAccelerators.Add(Menus.Key(key, with, act));
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        On(VirtualKey.N, ctrl, () => _ = model.Attempt(model.NewDoc));
        On(VirtualKey.T, ctrl | shift, () => _ = model.Attempt(model.Today));
        On(VirtualKey.F, ctrl | shift, () => Go(Section.Search.It));
        On(VirtualKey.Number1, ctrl, () => Go(Section.Shelf.It));
        On(VirtualKey.Number2, ctrl, () => Go(Section.All.It));
        On(VirtualKey.Number3, ctrl, () => Go(Section.Todos.It));
        On(VirtualKey.S, ctrl, Save);
        On(VirtualKey.P, ctrl, () => editor?.Print());
        On((VirtualKey)0xBC, ctrl, window.OpenSettings);
        On((VirtualKey)0xDC, ctrl, () => ShowSide(!isSideOpen));
        On(VirtualKey.Left, alt, () => model.Back());
        On(VirtualKey.GoBack, default, () => model.Back());
    }

    private void Go(Section section)
    {
        if (!isRoomy) ShowSide(false);
        model.Section = section;
        // 列表和正文一次只看一样的时候，换一栏就是不看那一篇了。
        if (section is Section.Shelf || !isSplit) model.Doc = null;
    }

    private void Moved()
    {
        if (shown != model.Section)
        {
            list?.Leave();
            shown = model.Section;
            list = shown switch
            {
                Section.Shelf => new ShelfView(model, adder),
                Section.Todos => new TodoView(model),
                Section.Search => new SearchView(model),
                Section.Bin => new BinView(model),
                _ => new DocList(model, shown),
            };
            middle.Child = list.Body;
            Appear(middle);
        }
        if (editor?.Id != model.Doc)
        {
            editor?.Leave();
            editor = model.Doc is { } id ? new EditorView(window, model, id, baton) : null;
            baton = default;
            page.Child = editor?.Body;
        }
        else editor?.Reveal();
        Fit();
    }

    /// <summary>换一栏的时候，内容轻轻浮上来。系统里关了动画就不动。</summary>
    private static void Appear(Border pane)
    {
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled || pane.Child is not UIElement child) return;
        var story = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(160)) };
        Storyboard.SetTarget(fade, child);
        Storyboard.SetTargetProperty(fade, "Opacity");
        story.Children.Add(fade);
        story.Begin();
    }

    private void ShowSide(bool isOpen)
    {
        if (isOpen == isSideOpen) return;
        isSideOpen = isOpen;
        if (isRoomy) memory.ShowsSide = isOpen;
        Fit();
    }

    /// <summary>照窗口多宽，决定几栏并排。</summary>
    private void Fit()
    {
        if (ActualWidth <= 0) return;
        var wasRoomy = isRoomy;
        isRoomy = ActualWidth >= 820;
        // 从宽变窄，侧栏先收起来，不盖住正看着的。
        if (wasRoomy && !isRoomy) isSideOpen = false;
        else if (!wasRoomy && isRoomy) isSideOpen = memory.ShowsSide;
        var isDocked = isRoomy && isSideOpen;
        var room = ActualWidth - (isDocked ? Sidebar.Wide : 0);
        isSplit = room >= 700 && model.Section is not Section.Shelf;
        var (showsList, showsPage) = (isSplit || editor is null, isSplit || editor is not null);

        side.Visibility = isSideOpen ? Visibility.Visible : Visibility.Collapsed;
        veil.Visibility = isSideOpen && !isRoomy ? Visibility.Visible : Visibility.Collapsed;
        middle.Visibility = showsList ? Visibility.Visible : Visibility.Collapsed;
        page.Visibility = showsPage ? Visibility.Visible : Visibility.Collapsed;
        rule.Visibility = isSplit ? Visibility.Visible : Visibility.Collapsed;
        var star = new GridLength(1, GridUnitType.Star);
        ColumnDefinitions[0].Width = new GridLength(isDocked ? Sidebar.Wide : 0);
        ColumnDefinitions[1].Width = isSplit ? new GridLength(Math.Clamp(Math.Round(room * 0.32), 280, 330)) : showsList ? star : new GridLength(0);
        ColumnDefinitions[2].Width = GridLength.Auto;
        ColumnDefinitions[3].Width = showsPage ? star : new GridLength(0);

        // 开侧栏的按钮在最左边那一栏里；侧栏开着，它就在侧栏的位置上。
        var isBare = !isDocked;
        list?.Bar.Fit(isBare ? [Toggle()] : [], !showsPage);
        var back = !isSplit ? Flat.Icon(Glyph.Back, "返回", () => model.Doc = null) : null;
        editor?.Bar.Fit([.. (isBare && !showsList ? [Toggle()] : Array.Empty<UIElement>()), .. (back is null ? Array.Empty<UIElement>() : [back])], true);
        SideButton(isDocked);
        model.IsSplit = isSplit;
        First();
    }

    private void First()
    {
        if (isSplit) model.ShowFirst();
    }

    private Flat? close;

    private void SideButton(bool isDocked)
    {
        if (close is not null) side.Children.Remove(close);
        close = Toggle();
        (close.VerticalAlignment, close.HorizontalAlignment, close.Margin) = (VerticalAlignment.Top, HorizontalAlignment.Left, new Thickness(12, (Bar.Tall - 32) / 2, 0, 0));
        side.Children.Add(close);
    }

    private Flat Toggle() => Flat.Icon(Glyph.Menu, isSideOpen ? "收起侧栏" : "打开侧栏", () => ShowSide(!isSideOpen), use: isSideOpen ? Use.SideInk2 : Use.Ink2);
}
