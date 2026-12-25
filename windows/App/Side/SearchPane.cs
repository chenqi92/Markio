using Markio.Design;
using Markio.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Windows.System;
using Windows.UI.Text;
using Span = Markio.Text.Span;

namespace Markio.Ui.Side;

/// <summary>在很多文件里找和换。结果和规矩在 <see cref="Sweeping"/>，这里只管摆。</summary>
internal sealed partial class SearchPane : Grid, IPart
{
    private readonly AppModel model;
    private readonly Hands hands;
    private readonly Border savedBar = new();
    private readonly StackPanel top = new() { Spacing = 6, Padding = new Thickness(10, 2, 10, 6) };
    private readonly Border told = new();
    private readonly Part quotes = new();
    private readonly FixedRows rows = new(25);
    private readonly LineField words, filler, only;
    private readonly ContentControl options = new() { IsTabStop = false, VerticalAlignment = VerticalAlignment.Center }, tools = new() { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };

    /// <summary>“只看这些文件”那一条打开着；以及按标签、按修改时间的收窄条件。</summary>
    private bool isFiltering;
    private string? filterTag;
    private int? filterDays;
    private int called;

    private readonly Taps taps;

    private Sweeping Sweep => model.Side.Sweep;

    public SearchPane(AppModel model, Hands hands)
    {
        (this.model, this.hands, taps) = (model, hands, new Taps(this));
        words = new LineField("查找", options, SideRow.Size, edge: Use.SideLine) { Press = (key, _) => Walk(key) || key == VirtualKey.Enter && Enter() };
        filler = new LineField("换成", null, SideRow.Size, edge: Use.SideLine) { Press = (key, _) => Walk(key) };
        only = new LineField("*.md, 日记/**, !归档/**", null, SideRow.Size, edge: Use.SideLine) { Press = (key, _) => Walk(key) || key == VirtualKey.Enter && Enter() };
        (words.Text, filler.Text, only.Text, isFiltering) = (Sweep.Query.Words, Sweep.Filler, Sweep.Only, Sweep.Only.Length > 0);
        words.Typed += now => Ask(() => Sweep.Query = Sweep.Query with { Words = now });
        only.Typed += now => Ask(() => Sweep.Only = now);
        filler.Typed += now =>
        {
            Sweep.Filler = now;
            Build();
        };
        foreach (var one in (UIElement[])[savedBar, words, filler, only, tools]) top.Children.Add(one);
        for (var at = 0; at < 3; at++) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        SetRow(quotes, 1);
        SetRow(told, 2);
        SetRow(rows, 3);
        foreach (var one in (UIElement[])[top, quotes, told, rows]) Children.Add(one);
        this.Named("查找");
        Sweep.Changed += Build;
        model.Side.Changed += Called;
        Build();
        Called();
        // 从树上右键来的，范围已经换过了。
        Ask(() => { });
    }

    public void Leave()
    {
        Sweep.Changed -= Build;
        model.Side.Changed -= Called;
    }

    void IPart.Enter() => words.Enter();

    /// <summary>又按了一次全库查找，光标回到输入框。</summary>
    private void Called()
    {
        if (model.Side.View != SideView.Search || called == model.Side.Searching) return;
        called = model.Side.Searching;
        filler.Text = Sweep.Filler;
        words.Enter();
        Ask(() => { });
    }

    private void Ask(Action change)
    {
        change();
        Build();
        _ = Sweep.Look();
    }

    private bool Enter()
    {
        if (Sweep.Files.Count == 0) _ = Sweep.Look(isAgain: true);
        else Walk(VirtualKey.Down);
        return true;
    }

    /// <summary>上下键在结果里走，光标还在输入框里。</summary>
    private bool Walk(VirtualKey key)
    {
        if (key is not (VirtualKey.Down or VirtualKey.Up) || Sweep.Walk(key == VirtualKey.Down ? 1 : -1) is not var (file, line)) return false;
        _ = Sweep.Open(file, line);
        return true;
    }

    // 摆

    private void Build()
    {
        var sweep = Sweep;
        savedBar.Child = BuildSavedSearchesBar();
        options.Content = QueryOptions.Of(sweep.Query, now => Ask(() => sweep.Query = now), Use.SideWash, Use.SideWashInk, Use.SideInk2);
        (filler.Visibility, only.Visibility) = (sweep.IsReplacing ? Visibility.Visible : Visibility.Collapsed, isFiltering ? Visibility.Visible : Visibility.Collapsed);
        var currentSpec = sweep.Query.Words.Trim();
        var isPinned = currentSpec.Length > 0 && model.IsSearchSaved(currentSpec);
        tools.Content = Make.Line("*,Auto,Auto,Auto,Auto", 2, Reach(), NarrowButton(),
            SideRow.Switch(Glyph.Pin, isPinned ? "取消钉住搜索" : "钉住这个搜索", isPinned, () =>
            {
                if (currentSpec.Length == 0) return;
                model.ToggleSavedSearch(currentSpec);
                Build();
            }),
            SideRow.Switch(Glyph.Filter, "只看这些文件", isFiltering, () =>
            {
                isFiltering = !isFiltering;
                if (!isFiltering) only.Text = "";
                Ask(() => sweep.Only = only.Text);
                if (isFiltering) only.Enter();
            }),
            SideRow.Switch(Glyph.Swap, "替换", sweep.IsReplacing, () => Replace(!sweep.IsReplacing)));
        told.Child = sweep.Report is { } report ? ReportBox.Of(sweep, report) : sweep.Query.Words.Length > 0 ? Summary() : null;
        quotes.Show(sweep.Quotes, () => sweep.Quotes.Count == 0 ? null : Make.Column(6, [.. sweep.Quotes.Select(Quote)]).With(it => it.Padding = new Thickness(10, 0, 10, 8)));
        var all = FilterSweepRows(sweep.Rows);
        var change = sweep.IsReplacing ? (sweep.Query, sweep.Filler) : default;
        rows.Show(all.Count, at => (all[at], change, IsLead(all[at]), model.Doc is { } doc && all[at] is SweepRow.OfFile file && file.File.Doc == doc), at => Row(all[at]));
        if (sweep.Lead is { } lead)
        {
            for (var at = 0; at < all.Count; at++) if (all[at] is SweepRow.OfLine line && line.Line.Key == lead) rows.Reveal(at);
        }
    }

    private UIElement? BuildSavedSearchesBar()
    {
        var saved = model.SavedSearches;
        if (saved.Count == 0) return null;
        var strip = Make.Row(4);
        foreach (var spec in saved)
        {
            var active = Sweep.Query.Words.Trim() == spec;
            var chip = new Flat(
                Make.Words(spec, Voice.Ui, 11.5, active ? 600 : 400, active ? Use.SideWashInk : Use.SideInk2).With(t => t.Margin = new Thickness(7, 2, 7, 2)),
                $"搜索：{spec}",
                () =>
                {
                    words.Text = spec;
                    Ask(() => Sweep.Query = Sweep.Query with { Words = spec });
                })
            {
                Background = Worn.Brush(active ? Use.SideWash : Use.Sunk),
                CornerRadius = new CornerRadius(5),
                AllowFocusOnInteraction = false,
            };
            Menus.Context(chip, () => Menus.Of(Menus.Item("取消钉住", Glyph.Close, () =>
            {
                model.ToggleSavedSearch(spec);
                Build();
            })));
            strip.Children.Add(chip);
        }
        return new ScrollViewer
        {
            Content = strip,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            IsTabStop = false,
        };
    }

    private Flat NarrowButton()
    {
        var parts = new List<string>();
        if (filterTag is { } t) parts.Add("#" + t);
        if (filterDays is { } d) parts.Add(d == 1 ? "今天" : $"{d}天");
        var label = parts.Count == 0 ? "筛选" : string.Join('·', parts);
        var btn = new Flat(
            Make.Words(label, Voice.Ui, 12, parts.Count > 0 ? 600 : 400, parts.Count > 0 ? Use.Accent : Use.SideInk2).With(w => w.Margin = new Thickness(5, 0, 5, 0)),
            "按标签或时间收窄",
            () => { })
        {
            Height = 24, AllowFocusOnInteraction = false,
        };
        btn.Click += (_, _) =>
        {
            var tagItems = new List<MenuFlyoutItemBase>
            {
                Menus.Toggle("全部标签", filterTag is null, () => { filterTag = null; Build(); }),
            };
            tagItems.AddRange(model.Tags.Take(24).Select(tc => Menus.Toggle($"#{tc.Name}（{tc.Count}）", filterTag == tc.Name, () => { filterTag = tc.Name; Build(); })));

            Menus.Of(
                Menus.Sub("标签", Glyph.Tag, tagItems),
                Menus.Sub("时间", Glyph.Today,
                [
                    Menus.Toggle("不限时间", filterDays is null, () => { filterDays = null; Build(); }),
                    Menus.Toggle("今天", filterDays == 1, () => { filterDays = 1; Build(); }),
                    Menus.Toggle("7 天内", filterDays == 7, () => { filterDays = 7; Build(); }),
                    Menus.Toggle("30 天内", filterDays == 30, () => { filterDays = 30; Build(); }),
                ]),
                filterTag is not null || filterDays is not null
                    ? Menus.Item("清除筛选", Glyph.Close, () => { (filterTag, filterDays) = (null, null); Build(); })
                    : null).ShowAt(btn);
        };
        return btn;
    }

    private IReadOnlyList<SweepRow> FilterSweepRows(IReadOnlyList<SweepRow> raw)
    {
        if (filterTag is null && filterDays is null) return raw;
        var cutoff = filterDays is { } days ? DateTimeOffset.Now.AddDays(-days) : (DateTimeOffset?)null;
        bool Matches(SweepFile sf)
        {
            var card = sf.Doc is { } id ? model.Card(id) : model.Docs.FirstOrDefault(c => c.Place == sf.Where.Place && c.Path == sf.Where.Path);
            if (card is null) return filterTag is null && cutoff is null;
            if (cutoff is { } minDate && card.Modified < minDate) return false;
            if (filterTag is { } wantedTag)
            {
                var hasFrontTag = card.AllProps.TryGetValue("tags", out var tv) && tv switch
                {
                    FrontValue.List(var arr) => arr.Any(x => x.Equals(wantedTag, StringComparison.OrdinalIgnoreCase) || x.StartsWith(wantedTag + "/", StringComparison.OrdinalIgnoreCase)),
                    FrontValue.Text(var s) => s.Equals(wantedTag, StringComparison.OrdinalIgnoreCase),
                    _ => false,
                };
                if (!hasFrontTag && !sf.Lines.Any(l => l.Text.Contains("#" + wantedTag, StringComparison.OrdinalIgnoreCase))) return false;
            }
            return true;
        }
        return
        [
            .. raw.Where(r => r switch
            {
                SweepRow.OfFile f => Matches(f.File),
                SweepRow.OfLine l => Matches(l.File),
                _ => true,
            }),
        ];
    }

    public void Replace(bool isOn)
    {
        Ask(() => Sweep.IsReplacing = isOn);
        // 要先露出来，光标才放得进去。
        if (isOn) (words.Text.Length > 0 ? filler : words).Enter();
    }

    private bool IsLead(SweepRow row) => row is SweepRow.OfLine line && line.Line.Key == Sweep.Lead;

    private Flat Reach()
    {
        var sweep = Sweep;
        var name = sweep.Reach switch
        {
            SweepReach.InPlace it => model.PlaceOf(it.Place)?.Name ?? "全部",
            SweepReach.InFolder it => it.Folder.Path,
            SweepReach.Tabs => "开着的标签",
            _ => "全部",
        };
        var line = Make.Line("Auto,Auto", 3, Make.Words(name, Voice.Ui, 12.5, use: Use.SideInk2), SideRow.Arrow(true, size: 13));
        line.Margin = new Thickness(3, 0, 0, 0);
        var button = new Flat(line, $"在哪里找：{name}", () => { }) { Height = 24, AllowFocusOnInteraction = false, HorizontalAlignment = HorizontalAlignment.Left };
        ToolTipService.SetToolTip(button, "在哪里找");
        MenuFlyoutItemBase One(string words, SweepReach reach) => Menus.Toggle(words, sweep.Reach == reach, () => Ask(() => sweep.Reach = reach));
        button.Click += (_, _) => Menus.Of([
            One("全部", SweepReach.All.It),
            .. model.Places.Select(place => One(place.Name, new SweepReach.InPlace(place.Id))),
            model.Books.Count > 0 ? Menus.Sub("文集", Glyph.Shelf, model.Books.Select(b => One(b.Name, new SweepReach.InFolder(new Where(b.Place, b.Folder))))) : null,
            sweep.Reach is SweepReach.InFolder own ? One(own.Folder.Path, own) : null,
            One("开着的标签", SweepReach.Tabs.It)]).ShowAt(button);
        return button;
    }

    private Grid Summary()
    {
        var sweep = Sweep;
        var about = sweep.Failure ?? (sweep.Count > 0 ? $"{sweep.Files.Count} 个文件，{sweep.Count:N0} 处" + (sweep.IsPaused ? "，太多了，先列这些" : "") : sweep.IsDone && sweep.Quotes.Count == 0 ? "没有找到" : "");
        var words = Make.Words(about, Voice.Ui, 12.5, use: sweep.Failure is null ? Use.SideInk2 : Use.Bad, leading: 1.35, lines: 3);
        Aloud.Follow(words);
        Button? act = sweep.IsPaused ? Small("接着找", () => _ = sweep.More()) : sweep.IsWriting || sweep.IsRunning && sweep.Count > 0 ? Small("停", sweep.Stop) : null;
        var all = sweep.IsReplacing ? Small("全部替换", () => _ = sweep.ReplaceAll()).With(it => it.IsEnabled = sweep.CanReplace) : null;
        var ring = sweep.IsRunning || sweep.IsWriting ? new ProgressRing { Width = 13, Height = 13, MinWidth = 0, MinHeight = 0, Foreground = Worn.Brush(Use.SideInk2) } : null;
        var line = Make.Line("*,Auto,Auto,Auto", 6, words, ring, act, all);
        (line.Padding, line.MinHeight) = (new Thickness(13, 0, 11, 6), 30);
        return line;
    }

    /// <summary>打的像问句，先摆两三句原文，点了跳到那一段。</summary>
    private Flat Quote(Passage one)
    {
        var words = Words(new HitWords(one.Quote, [.. one.Marks], []), Use.SideInk).With(it => (it.TextWrapping, it.MaxLines, it.LineHeight) = (TextWrapping.Wrap, 4, 19));
        var from = Make.Words(one.Section.Length > 0 && one.Section != one.Card.Name ? $"{one.Card.Name} · {one.Section}" : one.Card.Name, Voice.Ui, 12, use: Use.SideInk2);
        var round = new CornerRadius(Math.Min(Worn.Skin.Radius, 8));
        return new Flat(new Border { Child = Make.Column(2, words, from), Padding = new Thickness(9, 6, 9, 7), BorderBrush = Worn.Brush(Use.SideLine), BorderThickness = new Thickness(1), CornerRadius = round }, $"{one.Quote}，{one.Card.Name}", () => model.Show(one.Card.Id, one.Range))
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = round,
        };
    }

    internal static Button Small(string name, Action act)
    {
        var button = new Button { Content = name, FontSize = 12, Padding = new Thickness(9, 2, 9, 3), MinHeight = 0, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, AllowFocusOnInteraction = false };
        button.Click += (_, _) => act();
        return button;
    }

    // 一行

    private FrameworkElement Row(SweepRow row)
    {
        var sweep = Sweep;
        switch (row)
        {
            case SweepRow.OfFile { File: var file, IsOpen: var isOpen }:
                var name = Make.Words(file.Where.Name, Voice.Ui, SideRow.Size, 600, Use.SideInk);
                var folder = Make.Words(file.Where.Folder, Voice.Ui, 12, use: Use.SideInk2);
                var head = SideRow.Of(SideRow.Mark(SideRow.GlyphOf(FileNode.KindOf(file.Where.Path))), Make.Line("Auto,*", 6, name, folder), end: End(Make.Digits($"{file.Lines.Count}", 12, Use.SideInk2), "这个文件不换", () => sweep.Drop(file), out var over), arrow: SideRow.Arrow(isOpen)).Hovers();
                over(head);
                head.Tapped += (_, _) => sweep.Fold(file.Key);
                Menus.Context(head, () => Menus.Of(
                    Menus.Item("打开", Glyph.Doc, () => _ = hands.Open(file.Where)),
                    sweep.IsReplacing ? Menus.Item("这个文件不换", Glyph.Close, () => sweep.Drop(file)) : null,
                    Menus.Split(), Menus.Item("全部收起", null, () => sweep.FoldAll(true)), Menus.Item("全部展开", null, () => sweep.FoldAll(false))));
                ToolTipService.SetToolTip(head, file.Where.Path);
                return head.Told($"{file.Where.Name}，{file.Lines.Count} 处", isOpen ? "展开着" : "收着");
            case SweepRow.OfLine { Line: var line, File: var own }:
                return Line(line, own);
            case SweepRow.SkippedHead skipped:
                var more = SideRow.Of(null, Make.Words($"{skipped.Count} 个没能找", Voice.Ui, 12.5, use: Use.SideInk2), arrow: SideRow.Arrow(skipped.IsOpen)).Hovers();
                more.Tapped += (_, _) => sweep.ToggleSkipped();
                return more.Told($"{skipped.Count} 个没能找", skipped.IsOpen ? "展开着" : "收着");
            default:
                var one = ((SweepRow.Skipped)row).File;
                var why = one.Skipped ?? "";
                var gone = one.Where.Path.Length == 0 ? model.PlaceOf(one.Where.Place)?.Name ?? "" : one.Where.Name;
                var bare = SideRow.Of(SideRow.Mark(SideRow.GlyphOf(FileNode.KindOf(one.Where.Path))), Make.Line("Auto,*", 6, Make.Words(gone, Voice.Ui, 13, use: Use.SideInk2), Make.Words(why, Voice.Ui, 12, use: Use.SideInk2)));
                ToolTipService.SetToolTip(bare, why);
                return bare.Told($"{gone}：{why}");
        }
    }

    private Grid Line(SweepLine line, SweepFile file)
    {
        var sweep = Sweep;
        var isOn = sweep.Lead == line.Key;
        string? change = null;
        // 正写着一半的正则算不出来，先只显示找到的。
        if (sweep.IsReplacing && line.Hit is { } hit) try { change = hit.Replaced(sweep.Query, sweep.Filler); } catch (QueryException) { }
        var face = HitWords.Of(line.Text, [.. line.Marks], change);
        var words = Words(face, isOn ? Use.SideWashInk : Use.SideInk2);
        Action<Grid> over = _ => { };
        var row = SideRow.Of(null, words, isOn: isOn, end: change is null ? null : End(null, "这一处不换", () => sweep.Drop(line, file), out over)).Hovers();
        over(row);
        taps.Wire(row, () => _ = sweep.Open(file, line), () => _ = sweep.Open(file, line, isPassing: false));
        Menus.Context(row, () => Menus.Of(Menus.Item("打开", Glyph.Doc, () => _ = sweep.Open(file, line, isPassing: false)), change is null ? null : Menus.Item("这一处不换", Glyph.Close, () => sweep.Drop(line, file))));
        return row.Told(change is null ? face.Text : $"{line.Text.Trim()}，换成 {change}", isOn ? "选中" : "");
    }

    /// <summary>命中的字垫着荧光；要换的，旧的划掉，新的跟在后面标出来。</summary>
    internal static TextBlock Words(HitWords face, Use use)
    {
        var words = Make.Words("", Voice.Ui, 13, use: use);
        var (at, cuts) = (0, face.Marks.Select(mark => (mark, isOld: true)).Concat(face.Fresh.Select(mark => (mark, isOld: false))).OrderBy(it => it.mark.Start).ThenBy(it => !it.isOld));
        var light = new TextHighlighter { Background = Worn.Brush(Use.Mark), Foreground = Worn.Brush(Use.Ink) };
        foreach (var (mark, isOld) in cuts)
        {
            if (mark.Start > at) words.Inlines.Add(new Run { Text = face.Text[at..mark.Start] });
            if (mark.IsEmpty) continue;
            var isGoing = isOld && face.Fresh.Count > 0;
            words.Inlines.Add(new Run { Text = face.Text[mark.Start..mark.End], TextDecorations = isGoing ? TextDecorations.Strikethrough : TextDecorations.None, Foreground = Worn.Brush(isGoing ? Use.Bad : Use.Ink) });
            if (!isGoing) light.Ranges.Add(new TextRange { StartIndex = mark.Start, Length = mark.Length });
            at = mark.End;
        }
        if (at < face.Text.Length) words.Inlines.Add(new Run { Text = face.Text[at..] });
        if (light.Ranges.Count > 0) words.TextHighlighters.Add(light);
        return words;
    }

    /// <summary>行尾平常是几处，要换的时候鼠标放上去变成一个小叉。</summary>
    private Grid End(UIElement? calm, string name, Action drop, out Action<Grid> over)
    {
        var cross = Flat.Icon(Glyph.Close, name, drop, 14, Use.SideInk2).With(it => (it.Width, it.Height, it.Visibility) = (20, 20, Visibility.Collapsed));
        var both = new Grid { MinWidth = 20 };
        if (calm is FrameworkElement one) both.Children.Add(one.With(it => it.HorizontalAlignment = HorizontalAlignment.Right));
        both.Children.Add(cross);
        var isReplacing = Sweep.IsReplacing;
        over = row =>
        {
            if (!isReplacing) return;
            row.PointerEntered += (_, _) => Turn(true);
            row.PointerExited += (_, _) => Turn(false);
        };
        return both;

        void Turn(bool isOver)
        {
            cross.Visibility = isOver ? Visibility.Visible : Visibility.Collapsed;
            if (calm is not null) calm.Visibility = isOver ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}

/// <summary>改完了说一声：改了多少，哪些没改，能撤销。</summary>
internal static class ReportBox
{
    public static StackPanel Of(Sweeping sweep, ReplaceReport report)
    {
        var name = Make.Words(report.Files.Count == 0 ? "一处也没改" : $"改了 {report.Files.Count} 个文件里的 {report.Count} 处", Voice.Ui, 12.5, 600, Use.SideInk, 1.35, lines: 2);
        Aloud.Follow(name);
        var undo = sweep.IsWriting ? SearchPane.Small("停", sweep.Stop) : report.CanUndo ? SearchPane.Small("撤销", () => _ = sweep.Undo()) : null;
        var close = Flat.Icon(Glyph.Close, "收起", sweep.Forget, 14, Use.SideInk2).With(it => (it.Width, it.Height) = (22, 22));
        var box = Make.Column(3, Make.Line("*,Auto,Auto", 4, name, undo, close));
        foreach (var skip in report.Skipped.Take(6))
        {
            var why = Make.Words($"{(skip.Path.Length == 0 ? "" : Path.GetFileName(skip.Path) + "：")}{skip.Why}", Voice.Ui, 12, use: Use.SideInk2, leading: 1.35, lines: 2);
            ToolTipService.SetToolTip(why, skip.Path);
            box.Children.Add(why);
        }
        if (report.Skipped.Count > 6) box.Children.Add(Make.Words($"还有 {report.Skipped.Count - 6} 个没改", Voice.Ui, 12, use: Use.SideInk2));
        box.Padding = new Thickness(13, 0, 9, 8);
        return box;
    }
}
