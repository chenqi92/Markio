using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Markio.Ui;

/// <summary>书架：一层层立着的文集，底下是需要你拿主意的、最近写的、各个来源。</summary>
internal sealed partial class ShelfView : IPane
{
    private readonly AppModel model;
    private readonly AddPlace adder;
    private readonly MainWindow? window;
    private readonly Flat timelineBtn, statsBtn, intakeBtn, add;
    private readonly Grid body = new() { Background = Worn.Brush(Use.Page) };
    private readonly StackPanel column = new() { Margin = new Thickness(0, 12, 0, 48) };
    private readonly StackPanel side = new() { Spacing = 34 };
    private readonly Grid line = Make.Line("*,300", 56);
    private readonly Part shelves = new(), timeline = new(), needs = new(), recent = new(), sources = new();
    private bool? isWide;
    private double width;
    private bool showsAll;

    public Bar Bar { get; }
    public UIElement Body => body;

    public ShelfView(AppModel model, AddPlace adder, MainWindow? window = null)
    {
        (this.model, this.adder, this.window) = (model, adder, window);
        timelineBtn = Flat.SmallIcon(Glyph.History, "时间线", () => model.ShelfTimeline = !model.ShelfTimeline);
        statsBtn = Flat.SmallIcon(Glyph.Chart, "资料库统计", () =>
        {
            if (body.XamlRoot is { } root) _ = model.Attempt(() => StatsViews.ShowLibraryStats(root, model));
        });
        intakeBtn = Flat.SmallIcon(Glyph.Globe, "剪藏、导入与关系图", () => { });
        intakeBtn.Click += (_, _) =>
        {
            if (body.XamlRoot is not { } root) return;
            var serverPlace = model.FirstServerPlace;
            var waiting = model.TotalWaitingQuestions;
            Menus.Of(
                window is null ? null : Menus.Item("剪藏网页…", Glyph.Globe, () => _ = model.Attempt(() => WebClipDialog.Show(window, root, model))),
                window is null ? null : Menus.Item("导入别的笔记…", Glyph.PutDown, () => _ = model.Attempt(() => ImportWizardDialog.Show(window, root, model))),
                window is null ? null : Menus.Item("订阅…", Glyph.Bell, () => _ = model.Attempt(() => FeedsPane.ShowDialog(window, root, model))),
                Menus.Split(),
                Menus.Item("全库关系图…", Glyph.Diagram, () => _ = model.Attempt(() => NoteGraphDialog.Show(root, model, null))),
                window is null ? null : Menus.Item("导出静态网站…", Glyph.Share, () => _ = model.Attempt(() => StaticSiteExportDialog.Show(window, root, model))),
                window is not null && serverPlace is { } sp ? Menus.Split() : null,
                window is not null && serverPlace is { } sp1 ? Menus.Item("网站文集公开…", Glyph.Globe, () => _ = model.Attempt(() => ServerBookPublishDialog.Show(window, root, model, sp1))) : null,
                window is not null && serverPlace is { } sp2 ? Menus.Item(waiting > 0 ? $"访客问题（{waiting}）…" : "访客问题…", Glyph.Chat, () => _ = model.Attempt(() => ServerQuestionsDialog.Show(window, root, model, sp2))) : null)
                .ShowAt(intakeBtn);
        };
        add = Press.Pill(Glyph.Add, "新建", Acts.One(Does.NewDoc).Tip, () => _ = model.Attempt(model.NewDoc)).With(it => it.Margin = new Thickness(5, 0, 0, 0));
        Bar = new Bar("书架", timelineBtn, statsBtn, intakeBtn, add);
        body.Children.Add(Rows.Scroll(column));
        body.SizeChanged += (_, args) =>
        {
            if (Math.Abs(args.NewSize.Width - width) < 1) return;
            width = args.NewSize.Width;
            Build();
        };
        model.Changed += Build;
        model.StatusChanged += Build;
    }

    public void Leave()
    {
        model.Changed -= Build;
        model.StatusChanged -= Build;
    }

    private void Build()
    {
        add.Visibility = model.CanCreate(Section.Shelf.It) ? Visibility.Visible : Visibility.Collapsed;
        statsBtn.Visibility = model.Side.IsShown && width >= 760 ? Visibility.Collapsed : Visibility.Visible;
        Bar.Title = model.ShelfTimeline ? "时间线" : "书架";
        timelineBtn.Background = model.ShelfTimeline ? Worn.Brush(Use.Wash) : Worn.Brush(Tone.White.Faded(0));
        if (width <= 0 || !model.IsLoaded) return;
        var margin = width < 520 ? 20.0 : 36;
        if (model.ShelfTimeline)
        {
            isWide = null;
            foreach (var panel in (Panel[])[column, line, side]) panel.Children.Clear();
            timeline.Margin = new Thickness(margin, 8, margin, 0);
            column.Children.Add(timeline);
            Values<DocCard> allDocs = [.. model.Docs];
            timeline.Show((width, allDocs), TimelineView);
            return;
        }
        Lay(width >= 760, margin);
        Values<Book> books = [.. model.Books];
        Values<Place> places = [.. model.Places];
        Values<PlaceId> syncing = [.. model.Places.Where(it => model.Status.TryGetValue(it.Id, out var s) && s.IsSyncing).Select(it => it.Id)];
        Values<DocCard> cards = [.. model.Docs.Take(isWide == true ? 10 : 12)];
        shelves.Show((width, books, places, syncing, showsAll, model.CanCreate(Section.Shelf.It)), () => Shelves(margin));
        // 同步的时候进度一直在变，只有话变了才重搭，不然指着的、按着的会一闪一闪。
        List<Need> all = [.. Needs()];
        needs.Show((Values<(object, string)>)[.. all.Select(it => (it.Of, it.Words))], () => Needs(all));
        recent.Show((isWide, cards, (Values<string>)[.. cards.Select(it => it.Modified.Short())], places), () => Recent(cards, showsExcerpt: isWide == true));
        sources.Show((books, places), Sources);
    }

    /// <summary>宽的时候两栏：左边最近写的，右边要管的事；窄了排成一列。</summary>
    private void Lay(bool wide, double margin)
    {
        foreach (var part in (FrameworkElement[])[line, needs, recent, sources]) part.Margin = new Thickness(0);
        foreach (var part in wide ? (FrameworkElement[])[line] : [needs, recent, sources]) part.Margin = new Thickness(margin, 34, margin, 0);
        if (wide == isWide) return;
        isWide = wide;
        foreach (var panel in (Panel[])[column, line, side]) panel.Children.Clear();
        column.Children.Add(shelves);
        if (!wide)
        {
            foreach (var part in (Part[])[needs, recent, sources]) column.Children.Add(part);
            return;
        }
        side.Children.Add(needs);
        side.Children.Add(sources);
        Grid.SetColumn(side, 1);
        line.Children.Add(recent);
        line.Children.Add(side);
        column.Children.Add(line);
    }

    /// <summary>架子的板是一整条，从左到右，没放满的一层也到头。</summary>
    private StackPanel Shelves(double margin)
    {
        var all = new StackPanel();
        const double gap = 30;
        var room = width - margin * 2 + gap;
        var count = Math.Clamp((int)(room / 158), 2, 8);
        var each = Math.Min(150, Math.Floor(room / count - gap));
        var step = (room - gap - each) / Math.Max(1, count - 1);
        if (model.Books.Count == 0)
        {
            var floor = new Canvas { Height = Math.Round(each * CoverArt.Height / CoverArt.Width) + 28, Margin = new Thickness(0, 14, 0, 0) };
            var board = Make.Hairline(Use.Edge);
            board.Width = width - (margin - 16) * 2;
            Canvas.SetLeft(board, margin - 16);
            Canvas.SetTop(board, Math.Round(each * CoverArt.Height / CoverArt.Width));
            floor.Children.Add(board);
            var blank = BlankVolume(each);
            Canvas.SetLeft(blank, Math.Round(margin));
            floor.Children.Add(blank);
            all.Children.Add(floor);
            return all;
        }
        // 书太多就先摆两层，不把“最近”挤到底下去。
        var isLong = model.Books.Count > count * 2;
        foreach (var books in model.Books.Chunk(count).Take(isLong && !showsAll ? 2 : int.MaxValue))
        {
            var floor = new Canvas { Height = Math.Round(each * CoverArt.Height / CoverArt.Width) + 42, Margin = new Thickness(0, 14, 0, 0) };
            var board = Make.Hairline(Use.Edge);
            board.Width = width - (margin - 16) * 2;
            Canvas.SetLeft(board, margin - 16);
            Canvas.SetTop(board, Math.Round(each * CoverArt.Height / CoverArt.Width));
            floor.Children.Add(board);
            for (var at = 0; at < books.Length; at++)
            {
                var volume = Volume(books[at], each);
                Canvas.SetLeft(volume, Math.Round(margin + at * step));
                floor.Children.Add(volume);
            }
            all.Children.Add(floor);
        }
        if (isLong) all.Children.Add(More(margin));
        return all;
    }

    private Flat More(double margin)
    {
        var name = showsAll ? "收起" : $"全部 {model.Books.Count} 本";
        var arrow = Make.Icon(Glyph.Next, 17, Use.Ink2);
        (arrow.RenderTransformOrigin, arrow.RenderTransform) = (new Windows.Foundation.Point(0.5, 0.5), new RotateTransform { Angle = showsAll ? -90 : 90 });
        var line = Make.Line("Auto,Auto", 4, Make.Words(name, Voice.Ui, 13.5, 500, Use.Ink2), arrow);
        line.Padding = new Thickness(10, 7, 6, 7);
        return new Flat(line, name, () => { showsAll = !showsAll; Build(); }) { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, margin - 6, 0) };
    }

    /// <summary>书架没有书时摆一本空白封面，点了就新建。</summary>
    private Flat BlankVolume(double each)
    {
        var lift = new TranslateTransform();
        var high = Math.Round(each * CoverArt.Height / CoverArt.Width);
        var face = new Border
        {
            Width = each,
            Height = high,
            Background = Worn.Brush(Use.Raised),
            BorderBrush = Worn.Brush(Use.Edge),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 6)),
            RenderTransform = lift,
            Child = Make.Column(10,
                Make.Icon(Glyph.Add, 22, Use.Ink3).With(it => it.HorizontalAlignment = HorizontalAlignment.Center),
                Make.Words("新建", Voice.Heading, 13.5, 500, Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center))
                .With(it => (it.HorizontalAlignment, it.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center)),
        };
        var volume = new Flat(face, "新建文档", () => _ = model.Attempt(model.NewDoc))
        {
            Width = each,
            Foreground = Worn.Brush(Tone.Black.Faded(0)),
        };
        volume.PointerEntered += (_, _) => Motion.ToY(lift, -5, Motion.HoverMs);
        volume.PointerExited += (_, _) => Motion.ToY(lift, 0, Motion.HoverMs);
        return volume;
    }

    /// <summary>立在架子上的一本，下面写着有几篇。指上去抽出来一点；正在传时底边一条细线。</summary>
    private Flat Volume(Book book, double each)
    {
        var lift = new TranslateTransform();
        var cover = new Grid { RenderTransform = lift, Children = { new CoverView(book, each) }, Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 10) };
        if (model.Status.TryGetValue(book.Place, out var status) && status.IsSyncing)
        {
            cover.Children.Add(new ProgressBar
            {
                IsIndeterminate = !Motion.IsReduced,
                Value = 50,
                Height = 2,
                MinHeight = 0,
                Foreground = Worn.Brush(Use.Accent),
                Background = Worn.Brush(Tone.White.Faded(0)),
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false,
            });
        }
        // 来源都一样时不用说在哪里。
        var place = PlaceViews.Differ(model) ? model.PlaceOf(book.Place) : null;
        var foot = Make.Line("*,Auto", 8, Make.Digits($"{book.Count} 篇", 13, Use.Ink2), place is null ? null : Make.Icon(PlaceViews.Glyph(place), 16, Use.Ink3));
        foot.Margin = new Thickness(0, 12, 0, 0);
        var volume = new Flat(Make.Column(0, cover, foot), $"{book.Name}，{book.Count} 篇", () =>
        {
            var isAlt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (isAlt && window is not null)
            {
                _ = window.OpenApart(other =>
                {
                    other.Section = new Section.OfBook(book.Id);
                    return Task.CompletedTask;
                });
            }
            else
            {
                model.Section = new Section.OfBook(book.Id);
            }
        }) { Width = each, Foreground = Worn.Brush(Tone.Black.Faded(0)) };
        volume.PointerEntered += (_, _) => Motion.ToY(lift, -5, Motion.HoverMs);
        volume.PointerExited += (_, _) => Motion.ToY(lift, 0, Motion.HoverMs);
        if (window is not null)
        {
            Menus.Context(volume, () =>
            {
                if (body.XamlRoot is not { } root) return null;
                var canWrite = model.CanWrite(book.Place);
                var isFolder = book.Folder.Length > 0;
                return Menus.Of(
                    canWrite ? Menus.Item("在这里新建", Glyph.Add, () =>
                    {
                        model.Section = new Section.OfBook(book.Id);
                        _ = model.Attempt(model.NewDoc);
                    }) : null,
                    Menus.Item("在新窗口打开", Glyph.Window, () => _ = window.OpenApart(other =>
                    {
                        other.Section = new Section.OfBook(book.Id);
                        return Task.CompletedTask;
                    })),
                    canWrite && isFolder ? Menus.Item("改名…", Glyph.Edit, () => _ = model.Attempt(async () =>
                    {
                        if (await Menus.AskName(root, "改文集的名字", book.Name) is not { } next) return;
                        await model.Library.MoveFolder(book.Folder, next, book.Place);
                        await model.Refresh();
                    })) : null,
                    isFolder ? Menus.Item("在资源管理器里显示", Glyph.Folder, () => _ = model.Attempt(async () =>
                    {
                        var dir = Path.Combine(await model.Library.Location(book.Place), book.Folder.Replace('/', Path.DirectorySeparatorChar));
                        Platform.Reveal(dir);
                    })) : null,
                    Menus.Split(),
                    model.ServerSiteOf(book.Place) is not null
                        ? Menus.Item("公开到网站…", Glyph.Globe, () => _ = model.Attempt(() => ServerBookPublishDialog.Show(window, root, model, book.Place, book.Folder)))
                        : null,
                    Menus.Item("导出整本电子书（.epub）…", Glyph.Shelf, () => _ = model.Attempt(() => Node5Exporters.ExportBookEpub(window, model, book))),
                    Menus.Item("导出为静态网站…", Glyph.Globe, () => _ = model.Attempt(() => StaticSiteExportDialog.Show(window, root, model, initialBook: book))),
                    canWrite && isFolder ? Menus.Split() : null,
                    canWrite && isFolder ? Menus.Item("删除", Glyph.Bin, () => _ = model.Attempt(async () =>
                    {
                        if (!await Menus.Ask(root, $"删除“{book.Name}”？", $"里面的 {book.Count} 篇会一起放进回收站。", "删除")) return;
                        await model.Trash([new Where(book.Place, book.Folder)], isSure: true);
                    }), Use.Bad) : null);
            });
        }
        return volume;
    }

    /// <param name="Of">说的是谁。话一样，说的不是同一个，也要重搭。</param>
    private readonly record struct Need(object Of, Glyph Glyph, string Words, Func<Task> Act);

    /// <summary>要人拿主意的：没存进去的最急，再是断了的来源，再是两边都改过的、一下少了一大批的。</summary>
    private IEnumerable<Need> Needs()
    {
        foreach (var one in model.Rescues) yield return new(one.Id, Glyph.Doc, $"“{model.NameOf(one)}”还没存进去", () => model.Resume(one));
        foreach (var place in model.Broken)
        {
            yield return new(place, PlaceViews.Glyph(place), model.Complaint(place), () => adder.Mend(place, body.XamlRoot));
        }
        foreach (var copy in model.Clashes) yield return new(copy.Id, Glyph.Clash, $"《{model.ClashName(copy)}》两边都改过", () => ClashDialog.Show(body.XamlRoot, model, copy));
        foreach (var place in model.Held)
        {
            yield return new(place.Id, Glyph.Trouble, $"“{place.Name}”少了 {model.Status[place.Id].Held.Count} 篇，是你删的吗？", () => PlaceViews.AskHeld(body.XamlRoot, model, place));
        }
    }

    private StackPanel? Needs(List<Need> all)
    {
        if (all.Count == 0) return null;
        return Make.Column(0, [Make.Section("需要你").With(it => it.Margin = new Thickness(0, 0, 0, 6)), .. all.Select(it => NeedRow(it.Glyph, it.Words, () => _ = model.Attempt(it.Act)))]);
    }

    private static Flat NeedRow(Glyph glyph, string title, Action act)
    {
        var line = Make.Line("22,*,20", 12, Make.Icon(glyph, 21, Use.Need), Make.Words(title, Voice.Ui, 14.5, 550, leading: 1.4, lines: 2), Make.Icon(Glyph.Next, 19, Use.Ink3));
        line.Padding = new Thickness(8, 11, 4, 11);
        return new Flat(line, title, act) { Margin = new Thickness(-8, 0, -4, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    private StackPanel Recent(IReadOnlyList<DocCard> cards, bool showsExcerpt)
    {
        var rows = new List<UIElement>();
        foreach (var card in cards)
        {
            if (rows.Count > 0) rows.Add(Make.Hairline());
            rows.Add(DocRows.Line(model, card, showsExcerpt));
        }
        return Make.Column(0, [rows.Count == 0 ? null : Make.Section("最近").With(it => it.Margin = new Thickness(0, 0, 0, 6)), .. rows]);
    }

    private StackPanel Sources()
    {
        var rows = new List<UIElement>();
        foreach (var place in model.Places)
        {
            if (rows.Count > 0) rows.Add(Make.Hairline());
            var row = new Flat(PlaceViews.Row(model, place), place.Name, () => model.Section = new Section.OfPlace(place.Id)) { Margin = new Thickness(-8, 0, -8, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            Menus.Context(row, () => PlaceViews.Menu(model, adder, place, body.XamlRoot, window));
            rows.Add(row);
        }
        return Make.Column(0, [Make.Section("来源").With(it => it.Margin = new Thickness(0, 0, 0, 6)), .. rows]);
    }

    /// <summary>时间线看法：按天排全部文档，左边一条日期。</summary>
    private StackPanel TimelineView()
    {
        var stack = Make.Column(18);
        if (model.Docs.Count == 0)
        {
            stack.Children.Add(((FrameworkElement)Make.Empty(Glyph.Doc, "还没有文档")).With(e => e.Margin = new Thickness(0, 64, 0, 0)));
            return stack;
        }
        var byDay = model.Docs
            .OrderByDescending(d => d.Modified)
            .GroupBy(d => d.Modified.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

        foreach (var group in byDay)
        {
            var dateLabel = Make.Digits(group.Key, 13, Use.Ink2).With(t => (t.VerticalAlignment, t.Margin) = (VerticalAlignment.Top, new Thickness(0, 12, 0, 0)));
            var dayList = Make.Column(0);
            var first = true;
            foreach (var card in group)
            {
                if (!first) dayList.Children.Add(Make.Hairline());
                first = false;
                dayList.Children.Add(DocRows.Line(model, card, showsExcerpt: width >= 640));
            }
            var rail = new Border
            {
                Child = dayList,
                BorderBrush = Worn.Brush(Use.Line),
                BorderThickness = new Thickness(1.5, 0, 0, 0),
                Padding = new Thickness(18, 0, 0, 0),
            };
            stack.Children.Add(Make.Line(width >= 560 ? "104,*" : "84,*", 12, dateLabel, rail));
        }
        return stack;
    }
}
