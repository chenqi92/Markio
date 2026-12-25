using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Markio.Ui.Side;

/// <summary>侧栏里的一种看法。</summary>
internal interface IPart
{
    /// <summary>不看了，别再听着外面的动静。</summary>
    void Leave();

    /// <summary>键盘放进来。</summary>
    void Enter();
}

/// <summary>侧栏：看哪一处来源、看哪一样，和最底下的几件事。</summary>
internal sealed partial class SideBar : Grid
{
    private readonly AppModel model;
    private readonly Hands hands;
    private readonly Border switcher = new() { VerticalAlignment = VerticalAlignment.Center }, views = new() { Padding = new Thickness(10, 0, 10, 6) }, body = new();
    private IPart? part;
    private SideView? shown;
    private object? about;

    public SideBar(AppModel model, Hands hands)
    {
        (this.model, this.hands) = (model, hands);
        Background = Worn.Brush(Use.Side);
        foreach (var high in (GridLength[])[new GridLength(Bar.Tall), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto]) RowDefinitions.Add(new RowDefinition { Height = high });
        var fold = Flat.Icon(Glyph.Menu, Acts.One(Does.Side).Tip, () => hands.Run(Does.Side), use: Use.SideInk2);
        var top = Make.Line("*,Auto", 2, switcher, fold);
        top.Padding = new Thickness(10, 0, 8, 0);
        var calendarBtn = Flat.Icon(Glyph.Filter, "日记月历", () => { }, use: Use.SideInk2);
        calendarBtn.Click += (_, _) => DailyCalendarFlyout.Show(calendarBtn, model);
        var newBtn = Foot(Does.NewDoc);
        Menus.Context(newBtn, () => Menus.Of(
            Menus.Item("新建文档", Glyph.Add, () => hands.Run(Does.NewDoc), keys: Acts.One(Does.NewDoc).Label),
            Menus.Item("从模板新建…", Glyph.Doc, () => hands.Run(Does.FromTemplate)),
            Menus.Item("从剪贴板新建", Glyph.Copy, () => hands.Run(Does.FromClipboard), keys: Acts.One(Does.FromClipboard).Label),
            Menus.Item("随手记", Glyph.Flash, () => hands.Run(Does.QuickNote), keys: Acts.One(Does.QuickNote).Label)));
        var foot = Make.Line("Auto,Auto,Auto,Auto,*,Auto,Auto", 2,
            Foot(Does.Bin), Foot(Does.Settings), Foot(Does.Today), calendarBtn, null,
            Flat.Icon(Glyph.NewFolder, "新建文件夹", () => hands.Run(Does.NewFolder), use: Use.SideInk2), newBtn);
        foot.Padding = new Thickness(8, 3, 8, 3);
        foreach (var (one, row) in (IEnumerable<(FrameworkElement, int)>)[(top, 0), (views, 1), (body, 2), (Make.Column(0, Make.Hairline(Use.SideLine), foot), 3)])
        {
            SetRow(one, row);
            Children.Add(one);
        }
        model.Side.Changed += Build;
        model.Side.Tree.Changed += Switcher;
        model.Changed += Switcher;
        Build();
    }

    public void Leave()
    {
        model.Side.Changed -= Build;
        model.Side.Tree.Changed -= Switcher;
        model.Changed -= Switcher;
        part?.Leave();
    }

    /// <summary>键盘停在文件树里。</summary>
    public bool IsInTree => part is TreePane { IsHeld: true };

    public void Enter() => part?.Enter();

    public SearchPane? Search => part as SearchPane;

    /// <summary>点它不拿走焦点：正写着的，做完了接着写。</summary>
    private Flat Foot(Does does) => Flat.Icon(Acts.One(does).Glyph!, Acts.One(does).Tip, () => hands.Run(does), use: Use.SideInk2);

    private void Build()
    {
        Switcher();
        var view = model.Side.View;
        if (shown == view) return;
        shown = view;
        var names = (IReadOnlyList<(SideView View, string Name, Glyph Glyph)>)[(SideView.Files, "文件", Glyph.Folder), (SideView.Search, "查找", Glyph.Search), (SideView.Tags, "标签", Glyph.Tag), (SideView.Todos, "待办", Glyph.Todo)];
        views.Child = Make.Line("*,*,*,*", 4, [.. names.Select(it => SideRow.Switch(it.Glyph, it.Name, it.View == view, () => model.Side.Look(it.View), double.NaN, 17)
            .With(one => (one.HorizontalAlignment, one.Height, one.CornerRadius) = (HorizontalAlignment.Stretch, 26, new CornerRadius(Math.Min(Worn.Skin.Radius, 7)))))]);
        part?.Leave();
        part = view switch
        {
            SideView.Search => new SearchPane(model, hands),
            SideView.Tags => new TagsPane(model, hands),
            SideView.Todos => new TodosPane(model),
            _ => new TreePane(model, hands),
        };
        body.Child = (UIElement)part;
    }

    // 看哪一处来源，或者全部一起看

    private void Switcher()
    {
        var place = model.Side.Tree.Place is { } id ? model.PlaceOf(id) : null;
        if (switcher.Child is not null && Equals(about, place)) return;
        about = place;
        var name = place?.Name ?? "全部来源";
        var line = Make.Line("18,Auto,Auto,*", 8, Make.Icon(place is null ? Glyph.Layers : PlaceViews.Glyph(place), 18, Use.SideInk2), Make.Words(name, Voice.Ui, 14.5, 600, Use.SideInk),
            Make.Line("Auto,Auto", 6, place is null ? null : new PlaceMark(model, place.Id), SideRow.Arrow(true)));
        line.Margin = new Thickness(8, 0, 4, 0);
        // 名字太长的让它缩，箭头一直看得见。
        (line.ColumnDefinitions[1].Width, line.ColumnDefinitions[1].MaxWidth) = (GridLength.Auto, 250);
        var button = new Flat(line, $"来源：{name}", () => { }) { Height = 34, HorizontalAlignment = HorizontalAlignment.Stretch, AllowFocusOnInteraction = false };
        button.SizeChanged += (_, args) => line.ColumnDefinitions[1].MaxWidth = Math.Max(40, args.NewSize.Width - 80);
        button.Click += (_, _) => Menu(place).ShowAt(button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        switcher.Child = button;
    }

    private MenuFlyout Menu(Place? now)
    {
        void Choose(PlaceId? place)
        {
            model.Side.Tree.Place = place;
            // 只看这一处，找也就在这一处找。
            model.Side.Sweep.Reach = place is { } own ? new SweepReach.InPlace(own) : SweepReach.All.It;
            if (model.Side.View == SideView.Search) _ = model.Side.Sweep.Look();
        }
        var menu = Menus.Of([
            Menus.Toggle("全部来源", now is null, () => Choose(null)), .. model.Places.Select(place => Menus.Toggle(Named(place), now?.Id == place.Id, () => Choose(place.Id))),
            Menus.Split(), Menus.Sub("添加来源", Glyph.Add, hands.Adder.Items(XamlRoot)),
            .. now is null ? [] : PlaceViews.Items(model, hands.Adder, now, XamlRoot).Prepend(Menus.Split())]);
        return menu;
    }

    /// <summary>名字后面跟着这会儿怎么样。</summary>
    private string Named(Place place) => model.Status.GetValueOrDefault(place.Id) switch
    {
        { Progress: { } work } => $"{place.Name}　{work.Done} / {work.All}",
        { IsSyncing: true } => $"{place.Name}　正在同步",
        { Trouble: not null } => $"{place.Name}　没同步成",
        _ => place.Name,
    };
}
