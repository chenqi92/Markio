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
    private (SideView View, bool IsFeeds, bool HasFeeds)? shown;
    private object? about;

    public SideBar(AppModel model, Hands hands)
    {
        (this.model, this.hands) = (model, hands);
        Background = Worn.Brush(Use.Side);
        foreach (var high in (GridLength[])[new GridLength(Bar.Tall), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto]) RowDefinitions.Add(new RowDefinition { Height = high });
        var fold = Flat.SmallIcon(Glyph.Menu, Acts.One(Does.Side).Tip, () => hands.Run(Does.Side), 16.5, Use.SideInk2);
        var top = Make.Line("*,Auto", 2, switcher, fold);
        top.Padding = new Thickness(10, 0, 8, 0);
        var calendarBtn = Flat.SmallIcon(Glyph.Filter, "日记月历", () => { }, 15.5, Use.SideInk2);
        calendarBtn.Click += (_, _) => DailyCalendarFlyout.Show(calendarBtn, model);
        var newBtn = Press.Pill(Glyph.Add, "新建", Acts.One(Does.NewDoc).Tip, () => hands.Run(Does.NewDoc), isSide: true).With(it => it.Margin = new Thickness(3, 0, 0, 0));
        Menus.Context(newBtn, () => Menus.Of(
            Menus.Item("新建文档", Glyph.Add, () => hands.Run(Does.NewDoc), keys: Acts.One(Does.NewDoc).Label),
            Menus.Item("从模板新建…", Glyph.Doc, () => hands.Run(Does.FromTemplate)),
            Menus.Item("从剪贴板新建", Glyph.Copy, () => hands.Run(Does.FromClipboard), keys: Acts.One(Does.FromClipboard).Label),
            Menus.Item("随手记", Glyph.Flash, () => hands.Run(Does.QuickNote), keys: Acts.One(Does.QuickNote).Label),
            Menus.Split(),
            Menus.Item("剪藏网页…", Glyph.Globe, () => hands.Run(Does.ClipWeb)),
            Menus.Item("导入别的笔记…", Glyph.PutDown, () => hands.Run(Does.ImportNotes))));
        var foot = Make.Line("Auto,Auto,Auto,Auto,*,Auto,Auto", 1,
            Foot(Does.Bin), Foot(Does.Settings), Foot(Does.Today), calendarBtn, null,
            Flat.SmallIcon(Glyph.NewFolder, "新建文件夹", () => hands.Run(Does.NewFolder), 16, Use.SideInk), newBtn);
        foot.Padding = new Thickness(8, 5, 8, 5);
        foreach (var (one, row) in (IEnumerable<(FrameworkElement, int)>)[(top, 0), (views, 1), (body, 2), (Make.Column(0, Make.Hairline(Use.SideLine), foot), 3)])
        {
            SetRow(one, row);
            Children.Add(one);
        }
        model.Side.Changed += Build;
        model.Side.Tree.Changed += Switcher;
        model.Changed += Switcher;
        model.FeedsChanged += Build;
        Build();
    }

    public void Leave()
    {
        model.Side.Changed -= Build;
        model.Side.Tree.Changed -= Switcher;
        model.Changed -= Switcher;
        model.FeedsChanged -= Build;
        part?.Leave();
    }

    /// <summary>键盘停在文件树里。</summary>
    public bool IsInTree => part is TreePane { IsHeld: true };

    public void Enter() => part?.Enter();

    public SearchPane? Search => part as SearchPane;

    /// <summary>点它不拿走焦点：正写着的，做完了接着写。</summary>
    private Flat Foot(Does does) => Flat.SmallIcon(Acts.One(does).Glyph!, Acts.One(does).Tip, () => hands.Run(does), 15.5, Use.SideInk2);

    private void Build()
    {
        Switcher();
        var view = model.Side.View;
        var hasFeeds = model.HasFeedSubscriptions;
        var isFeeds = model.Side.IsShowingFeeds && hasFeeds;
        var state = (view, isFeeds, hasFeeds);
        if (shown == state) return;
        shown = state;

        var tabs = new List<(string Name, Glyph Glyph, bool IsOn, Action Pick)>
        {
            ("文件", Glyph.Folder, !isFeeds && view == SideView.Files, () => model.Side.Look(SideView.Files)),
            ("查找", Glyph.Search, !isFeeds && view == SideView.Search, () => model.Side.Look(SideView.Search)),
            ("标签", Glyph.Tag, !isFeeds && view == SideView.Tags, () => model.Side.Look(SideView.Tags)),
            ("待办", Glyph.Todo, !isFeeds && view == SideView.Todos, () => model.Side.Look(SideView.Todos)),
        };
        if (hasFeeds)
        {
            tabs.Add(("订阅", Glyph.Bell, isFeeds, () => model.Side.ShowFeeds()));
        }
        var cols = string.Join(',', tabs.Select(_ => "*"));
        var strip = Make.Line(cols, 2, [.. tabs.Select(it => SideRow.Switch(it.Glyph, it.Name, it.IsOn, it.Pick, double.NaN, 15.5)
            .With(one => (one.HorizontalAlignment, one.Height, one.CornerRadius) = (HorizontalAlignment.Stretch, 24, new CornerRadius(Math.Min(Worn.Skin.Radius, 6)))))]);
        views.Child = new Border
        {
            Child = strip,
            Padding = new Thickness(2),
            CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius + 1, 8)),
            Background = Worn.Brush(Worn.Look[Use.SideLine].Faded(0.42)),
        };
        part?.Leave();
        part = isFeeds
            ? new FeedsPane(hands.Window, model)
            : view switch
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
            .. now is null ? [] : PlaceViews.Items(model, hands.Adder, now, XamlRoot, hands.Window).Prepend(Menus.Split())]);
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
