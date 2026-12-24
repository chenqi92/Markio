using Markio.Tests.Library;
using Markio.Tests.Text;
using Markio.Tests.Writing;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Model;

/// <summary>标签、前进后退、重开放回来、文件树、快速打开、全库查找替换。</summary>
public class TabTests : DesktopBench
{
    private static DocCard Card(int number, string? path = null) => new(new Guid(number, 0, 0, new byte[8]), Guid.Empty, path ?? $"{number}.md", $"{number}", "", default);

    private static string Row(Tabs tabs) => string.Join(' ', tabs.List.Select(tab => (tab.IsPinned ? "^" : "") + tab.Name + (tab.IsPassing ? "~" : "")));

    private static Tabs Opened(params int[] numbers)
    {
        var tabs = new Tabs();
        foreach (var number in numbers) tabs.Open(Card(number), tabs.List.Count > 0 ? tabs.List[^1].Id : null);
        return tabs;
    }

    [Fact]
    public void 只看一眼的换掉不越开越多()
    {
        var tabs = Opened(1, 2);
        Assert.Null(tabs.Open(Card(3), Card(1).Id, isPassing: true));
        Assert.Equal("1 3~ 2", Row(tabs));
        Assert.Equal(Card(3).Id, tabs.Open(Card(4), Card(3).Id, isPassing: true));
        Assert.Equal("1 4~ 2", Row(tabs));
        // 已经开着的，只看一眼也不会变成临时的；固定住以后再点别的，它留着。
        tabs.Open(Card(1), Card(4).Id, isPassing: true);
        tabs.Keep(Card(4).Id);
        tabs.Open(Card(5), Card(1).Id, isPassing: true);
        Assert.Equal("1 5~ 4 2", Row(tabs));
        tabs.Open(Card(5), null);
        Assert.Equal("1 5 4 2", Row(tabs));
    }

    [Fact]
    public void 固定的在最前_关别的不关它()
    {
        var tabs = Opened(1, 2, 3, 4);
        tabs.Pin(Card(3).Id, true);
        tabs.Pin(Card(1).Id, true);
        Assert.Equal("^3 ^1 2 4", Row(tabs));
        tabs.Move(Card(4).Id, 0);
        Assert.Equal("^3 ^1 4 2", Row(tabs));
        tabs.Move(Card(3).Id, 9);
        Assert.Equal("^1 ^3 4 2", Row(tabs));
        Assert.Equal([Card(2).Id], tabs.Ids(Tabs.Others.Rest, Card(4).Id));
        Assert.Equal([Card(4).Id], tabs.Ids(Tabs.Others.Left, Card(2).Id));
        Assert.Equal([Card(4).Id, Card(2).Id], tabs.Ids(Tabs.Others.All));
        tabs.Pin(Card(1).Id, false);
        Assert.Equal("^3 1 4 2", Row(tabs));
        Assert.Equal((Card(2).Id, Card(3).Id), (tabs.Beside(Card(3).Id, -1), tabs.Beside(Card(2).Id, 1)));
    }

    [Fact]
    public void 关掉的放回原处_最多二十个()
    {
        var tabs = Opened([.. Enumerable.Range(1, 30)]);
        tabs.Close([Card(5).Id]);
        tabs.Reopen(Card(5, "换了地方/5.md"));
        Assert.Equal("换了地方/5.md", tabs.List[4].Path);
        tabs.Close(Enumerable.Range(1, 25).Select(number => Card(number).Id));
        Assert.Equal(20, tabs.Closed.Count);
        for (var number = 25; number > 5; number--) tabs.Reopen(Card(number));
        Assert.Equal(25, tabs.List.Count);
        // 文件没了的，不放回来，也不再问。
        tabs.Close([Card(30).Id]);
        tabs.Reopen(null);
        Assert.Equal((24, 0), (tabs.List.Count, tabs.Closed.Count));
    }

    [Fact]
    public void 按最近用过的换_松开才算()
    {
        var tabs = Opened(1, 2, 3);
        Assert.Equal(Card(2).Id, tabs.Cycle(1, Card(3).Id));
        Assert.Equal(Card(1).Id, tabs.Cycle(1, Card(2).Id));
        tabs.Settle(Card(1).Id);
        Assert.Equal([Card(1).Id, Card(3).Id, Card(2).Id], tabs.Used);
        Assert.Equal(Card(3).Id, tabs.Cycle(1, Card(1).Id));
    }

    [Fact]
    public void 同名的说在哪个文件夹()
    {
        var tabs = new Tabs();
        foreach (var card in (DocCard[])[Card(1, "归档/周报.md"), Card(2, "项目/周报.md"), Card(3, "首页.md")]) tabs.Open(card, null);
        Assert.Equal(["归档", "项目", null], tabs.List.Select(tabs.Hint));
    }

    [Fact]
    public void 前进后退跳过去不了的()
    {
        var (journey, gone) = (new Journey(), Card(2).Id);
        foreach (var number in (int[])[1, 2, 3]) journey.Leave(new Journey.Stop(Card(number).Id, number));
        var here = new Journey.Stop(Card(4).Id);
        Assert.Equal(new Journey.Stop(Card(3).Id, 3), journey.Go(true, here, stop => stop.Doc != gone));
        Assert.Equal(new Journey.Stop(Card(1).Id, 1), journey.Go(true, new Journey.Stop(Card(3).Id, 3), stop => stop.Doc != gone));
        Assert.False(journey.CanGoBack);
        Assert.Equal(new Journey.Stop(Card(3).Id, 3), journey.Go(false, new Journey.Stop(Card(1).Id, 1), _ => true));
        Assert.Equal(here, journey.Go(false, new Journey.Stop(Card(3).Id, 3), _ => true));
        journey.Leave(here);
        Assert.False(journey.CanGoAhead);
    }

    // 接上资料库

    /// <summary>一个窗口：像界面那样，换到哪一篇就把编辑器接过来。</summary>
    private sealed class Window(AppModel model)
    {
        public AppModel Model => model;
        public Editor? Editor { get; private set; }

        /// <summary>等标签定下来，把那一篇摆上。</summary>
        public async Task<Editor> Seat()
        {
            await Handy.Until(() => Task.FromResult(model.Doc is not null), "有一篇开着");
            // 关掉了的不能再用，哪怕又开了同一篇。
            if (Editor is { IsClosed: false } same && same.Doc == model.Doc)
            {
                same.Arrive();
                return same;
            }
            Editor?.Detach();
            Editor = await model.Edit(model.Doc!.Value, Skins.Page(), new EvenRuler()) ?? throw new InvalidOperationException("没打开");
            Editor.Attach(new CodePaper(Editor));
            Editor.Arrive();
            return Editor;
        }

        public async Task<Editor> Open(PlaceId place, string path, Span? at = null, bool isPassing = false)
        {
            Assert.True(await model.Open(new Where(place, path), at, isPassing));
            return await Seat();
        }
    }

    private static async Task<Window> Desktop(FileLibrary library)
    {
        var model = new AppModel(library, new Memory());
        await model.Refresh();
        await model.ShowTrees();
        await model.Restore();
        return new Window(model);
    }

    /// <summary>两篇同名的和一个外面的文字文件，来回切二十次，关掉、恢复、重开。</summary>
    [Fact]
    public void 几篇来回切_关了恢复_重开还是那样() => Loop.Run(async () =>
    {
        var (desk, away) = (await Desk(("项目/周报.md", "# 周报\n\n项目\n"), ("归档/周报.md", "# 周报\n\n归档\n")), Scratch());
        away.Put("外面的\n第二行\n", "临时.txt");
        var window = await Desktop(desk.Library);
        var model = window.Model;
        var ids = new List<DocId>();
        foreach (var path in (string[])["项目/周报.md", "归档/周报.md"]) ids.Add((await window.Open(desk.Place, path)).Doc);
        await model.Open(away.File("临时.txt"));
        ids.Add((await window.Seat()).Doc);
        Assert.Equal(["项目", "归档", null], model.Tabs.List.Select(model.Tabs.Hint));
        for (var turn = 0; turn < 21; turn++)
        {
            model.Turn(ids[turn % 3]);
            var editor = await window.Seat();
            Assert.Equal(ids[turn % 3], editor.Doc);
            if (turn < 3)
            {
                editor.Turn(ViewMode.Source);
                editor.Hold(Carets.At(turn + 1));
                editor.Act(new CaretAction.Type($"{turn}"));
            }
            // 光标停在各自刚写过的地方，撤销也还是各自的。
            Assert.True(editor.Carets.Ranges[0] == Span.At(turn % 3 + 2), $"{turn} {editor.Carets.Ranges} {editor.Draft.Text.Show()}");
            Assert.True(editor.Draft.CanUndo);
        }
        Assert.Equal(3, model.Editors.Count);
        await Handy.Until(() => Task.FromResult(away.Text("临时.txt") == "外面的2\n第二行\n"), "自己存进去");

        Assert.Empty(await model.CloseTabs([ids[2]]));
        Assert.Equal(ids[1], model.Doc);
        await model.Finished();
        await model.ReopenTab();
        Assert.Equal(ids[2], model.Doc);
        Assert.Equal([Span.At(4)], (await window.Seat()).Carets.Ranges);
        await model.CloseTabs([ids[0]]);
        await model.Quit();

        var again = await Desktop(Library(desk.Home));
        Assert.Equal(ids.Skip(1), again.Model.Tabs.List.Select(tab => tab.Id));
        Assert.Equal(ids[2], again.Model.Doc);
        // 别的点到才读。
        Assert.Empty(again.Model.Editors);
        var last = await again.Seat();
        Assert.Equal((ViewMode.Source, 4), (last.Mode, last.Carets.Ranges[0].Start));
        await again.Model.ReopenTab();
        Assert.Equal((ids[0], 0), (again.Model.Doc, again.Model.Tabs.List.ToList().FindIndex(tab => tab.Id == ids[0])));
        Assert.Equal([Span.At(2)], (await again.Seat()).Carets.Ranges);
        Assert.Equal("#0 周报\n\n项目\n", desk.Folder.Text("项目/周报.md"));
        Assert.Equal(["临时.txt"], away.All().Keys);
        await again.Model.Quit();
    });

    [Fact]
    public void 看一眼的换来换去_改了字就固定() => Loop.Run(async () =>
    {
        var desk = await Desk(("一.md", "1\n"), ("二.txt", "2\n"), ("三.md", "3\n"));
        var window = await Desktop(desk.Library);
        var model = window.Model;
        foreach (var path in (string[])["一.md", "二.txt", "三.md"]) await window.Open(desk.Place, path, isPassing: true);
        Assert.Equal("三~", Row(model.Tabs));
        await model.Finished();
        Assert.Single(model.Editors);
        (await window.Seat()).Turn(ViewMode.Source);
        window.Editor!.Act(new CaretAction.Type("改"));
        Assert.Equal("三", Row(model.Tabs));
        await window.Open(desk.Place, "一.md", isPassing: true);
        Assert.Equal("三 一~", Row(model.Tabs));
        // 退回去的还只是看一眼，不会越退标签越多。
        model.Travel(isBack: true);
        Assert.Equal((await desk.Id("三.md"), true), (model.Doc!.Value, model.CanGoAhead));
        model.Travel(isBack: false);
        Assert.Equal(await desk.Id("一.md"), model.Doc);
        await model.Quit();
        Assert.Equal("改3\n", desk.Folder.Text("三.md"));
    });

    /// <summary>别处改了它，不算人在写，还只是看一眼。</summary>
    [Fact]
    public void 看一眼的在别处改了还是看一眼() => Loop.Run(async () =>
    {
        var desk = await Desk(("一.md", "1\n"));
        var window = await Desktop(desk.Library);
        var editor = await window.Open(desk.Place, "一.md", isPassing: true);
        desk.Folder.Put("别处写的\n", "一.md");
        await desk.Library.Refresh(desk.Place);
        await Handy.Until(() => Task.FromResult(editor.Draft.Text == "别处写的\n"), "并进来");
        await Task.Delay(50);
        Assert.Equal("一~", Row(window.Model.Tabs));
        await window.Model.Quit();
    });

    [Fact]
    public void 跳到搜索结果再退回来_还在原处() => Loop.Run(async () =>
    {
        var desk = await Desk(("一.txt", "a\nb\nc\nd\n"), ("二.txt", "x\ny\nz\n"));
        var window = await Desktop(desk.Library);
        var editor = await window.Open(desk.Place, "一.txt");
        editor.Go(3);
        await window.Open(desk.Place, "二.txt", new Span(4, 5));
        Assert.Equal([new Span(4, 5)], window.Editor!.Carets.Ranges);
        window.Model.Travel(isBack: true);
        Assert.Equal(4, (await window.Seat()).Selected.Start);
        window.Model.Travel(isBack: true);
        Assert.Equal(0, (await window.Seat()).Selected.Start);
        await window.Model.Quit();
    });

    [Fact]
    public void 二十个标签重开很快就能写() => Loop.Run(async () =>
    {
        var desk = await Desk([.. Enumerable.Range(0, 20).Select(at => ($"{at}.md", $"# 第 {at} 篇\n\n" + string.Concat(Enumerable.Repeat("一段**话**。\n\n", 2000))))]);
        var window = await Desktop(desk.Library);
        for (var at = 0; at < 20; at++) await window.Open(desk.Place, $"{at}.md");
        await window.Model.Quit();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var again = await Desktop(Library(desk.Home));
        var editor = await again.Seat();
        var opened = clock.Elapsed.TotalMilliseconds;
        Assert.Equal((20, 1), (again.Model.Tabs.List.Count, again.Model.Editors.Count));
        editor.Turn(ViewMode.Source);
        editor.Act(new CaretAction.Type("写"));
        clock.Restart();
        again.Model.TurnBeside(-1);
        await again.Seat();
        Console.WriteLine($"二十个标签重开到能写 {opened:F0} ms，换一个标签 {clock.Elapsed.TotalMilliseconds:F0} ms");
        Assert.True(opened < 3000, $"{opened}");
        await again.Model.Quit();
    });

    // 文件树里做事

    [Fact]
    public void 树里新建改名挪动扔掉_标签跟着() => Loop.Run(async () =>
    {
        var desk = await Desk(("首页.md", "[[项目/周报]]\n"), ("项目/周报.md", "# 周报\n"), ("归档/旧.md", "旧\n"));
        var window = await Desktop(desk.Library);
        var (model, tree, place) = (window.Model, window.Model.Side.Tree, desk.Place);
        Assert.Contains(tree.Rows, row => row.Name == "首页");
        var editor = await window.Open(place, "项目/周报.md");
        model.FollowTab();
        Assert.Equal([new Where(place, "项目/周报.md")], tree.Picked);

        model.StartRenaming(new Where(place, "项目/周报.md"));
        Assert.Equal("周报", model.NameToEdit(new Where(place, "项目/周报.md")));
        Assert.True(await model.Named("十二月周报"));
        Assert.Null(tree.Naming);
        Assert.Equal(("[[项目/十二月周报]]\n", "十二月周报"), (desk.Folder.Text("首页.md"), model.Tabs.List[0].Name));
        Assert.Equal("项目/十二月周报.md", editor.Card.Path);
        // 撞了名的没改成，名字框还在。
        model.StartRenaming(new Where(place, "归档/旧.md"));
        desk.Folder.Put("占着\n", "归档/新.md");
        Assert.False(await model.Named("新"));
        Assert.NotNull(tree.Naming);
        tree.Naming = null;

        Assert.False(model.CanMove([new Where(place, "项目")], new Where(place, "项目")));
        await model.Move([new Where(place, "项目/十二月周报.md")], new Where(place, "归档"));
        Assert.Equal(("[[归档/十二月周报]]\n", "归档/十二月周报.md"), (desk.Folder.Text("首页.md"), model.Tabs.List[0].Path));

        model.StartNaming(new Where(place, "归档"), isFolder: false);
        Assert.Contains(tree.Rows, row => row is TreeRow.Fresh { Depth: > 0 });
        Assert.True(await model.Named("配置.yaml"));
        await window.Seat();
        Assert.Equal(("配置.yaml", false), (model.Tabs[model.Doc!.Value]!.Name, window.Editor!.Card.IsDoc));

        // 装着东西的先问一句。
        await desk.Library.Refresh(place);
        await model.Refresh();
        Assert.Equal(4, await model.Trash([new Where(place, "归档")]));
        Assert.True(File.Exists(desk.Folder.File("归档/旧.md")));
        window.Editor.Act(new CaretAction.Type("最后几个字"));
        Assert.Equal(0, await model.Trash([new Where(place, "归档")], isSure: true));
        Assert.Empty(model.Tabs.List);
        Assert.Equal(["首页.md"], desk.Folder.All().Keys);
        var bin = await desk.Library.Binned();
        Assert.Equal(4, bin.Count);
        await desk.Library.Restore(bin.Single(one => one.Path == "归档/配置.yaml"));
        Assert.Equal("最后几个字", desk.Folder.Text("归档/配置.yaml"));
        await model.Quit();
    });

    [Fact]
    public void 树的键盘和多选() => Loop.Run(async () =>
    {
        var desk = await Desk(("a/1.md", "1"), ("a/2.md", "2"), ("a/b/3.md", "3"), ("c.txt", "c"), ("图.png", "x"));
        var window = await Desktop(desk.Library);
        var tree = window.Model.Side.Tree;
        tree.Place = desk.Place;
        Assert.Equal("a c.txt", Shown());
        tree.MoveToEnd(isBottom: false);
        tree.GoIn();
        Assert.Equal("a b 1 2 c.txt", Shown());
        tree.GoIn();
        Assert.Equal("b", tree.LeadRow!.Name);
        tree.GoIn();
        Assert.Equal("a b 3 1 2 c.txt", Shown());
        tree.Jump("2");
        Assert.Equal("a/2.md", tree.LeadRow!.Where!.Path);
        tree.Move(-1, isExtending: true);
        Assert.Equal(["a/1.md", "a/2.md"], tree.Picked.Select(own => own.Path));
        // 选中的文件夹里面的不再单独算；收起来看不见的不算选中。
        tree.Pick(tree.Rows[0], Reach.Toggle);
        Assert.Equal(["a"], tree.Picked.Select(own => own.Path));
        tree.Pick(tree.Rows[2]);
        tree.Set(new Where(desk.Place, "a/b"), false);
        Assert.Empty(tree.Picked);
        tree.GoOut();
        tree.ShowsExtras = true;
        Assert.Contains("图.png", Shown());
        window.Model.Sort(TreeOrder.NameDown, showsExtras: false);
        Assert.Equal("a b 2 1 c.txt", Shown());
        tree.Reveal(new Where(desk.Place, "a/b/3.md"));
        Assert.Equal("a/b/3.md", tree.LeadRow!.Where!.Path);
        // 收藏和最近打开在上面，名字一样的说在哪里。
        await window.Model.Star(new Where(desk.Place, "a/1.md"), true);
        await window.Open(desk.Place, "a/1.md");
        await window.Model.NoteRecents();
        Assert.Equal(["Stars", "1", "Recents", "1", "Files"], tree.Rows.Take(5).Select(row => row is TreeRow.Head head ? $"{head.Part}" : row.Name));
        Assert.Contains("1", tree.Twins);
        await window.Model.Quit();

        string Shown() => string.Join(' ', tree.Rows.Select(row => row.Name));
    });

    // 快速打开

    [Fact]
    public void 快速打开() => Loop.Run(async () =>
    {
        var desk = await Desk(("项目/会议纪要.md", "# 会议\n\n## 决定\n\n#工作\n"), ("会议室.txt", "a\nb\n"), ("归档/别的.md", "x"), ("图.png", "x"));
        var window = await Desktop(desk.Library);
        await window.Open(desk.Place, "项目/会议纪要.md");
        await Handy.Until(() => Task.FromResult(window.Editor!.Headings.Count == 2), "大纲");
        var quick = new QuickOpen(window.Model, ["新建文档", "排序"]);
        // 最近打开过的排在前面；没有这一篇的能照着新建。
        var found = await quick.Look("会议");
        Assert.Equal(["会议纪要", "会议室.txt"], found!.OfType<QuickItem.File>().Select(item => item.Name));
        Assert.Equal("项目", ((QuickItem.File)found![0]).Note);
        Assert.Equal("会议", Assert.Single(found!.OfType<QuickItem.Create>()).Name);
        Assert.Equal("会议纪要", Assert.IsType<QuickItem.File>(Assert.Single((await quick.Look(""))!)).Name);
        Assert.Equal("排序", Assert.IsType<QuickItem.Act>(Assert.Single((await quick.Look("> 排"))!)).Name);
        Assert.Equal("决定", Assert.IsType<QuickItem.Section>(Assert.Single((await quick.Look("#决"))!)).Heading.Text);
        Assert.Equal(new QuickItem.Tag("工作", 1, [new Span(0, 1)]), Assert.Single((await quick.Look("@工"))!));
        Assert.True(await quick.Pick((await quick.Look("会议室"))![0]));
        await window.Seat();
        Assert.True(await quick.Pick(Assert.Single((await quick.Look(":2:1"))!)));
        Assert.Equal(2, window.Editor!.Caret.Line);
        await window.Model.Quit();
    });

    // 全库查找和替换

    [Fact]
    public void 全库找_去掉几处再换_撤销() => Loop.Run(async () =>
    {
        var files = new Dictionary<string, string> { ["一.md"] = "ID-007 id-003\nID-042\n", ["二.txt"] = "ID-100\n", ["归档/三.md"] = "ID-200\n" };
        var desk = await Desk([.. files.Select(one => (one.Key, one.Value))]);
        var window = await Desktop(desk.Library);
        var sweep = window.Model.Side.Sweep;
        (sweep.Query, sweep.Only) = (new Query("ID-([0-9]{3})", IsRegex: true, IsCaseSensitive: true), "!归档/**");
        await sweep.Look();
        Assert.Equal((3, true, false), (sweep.Count, sweep.IsDone, sweep.CanReplace));
        (sweep.IsReplacing, sweep.Filler) = (true, "NO-$1");
        await sweep.Look();
        Assert.True(sweep.CanReplace);
        // 汉字照拼音排，二在一前面。
        Assert.Equal(["二.txt", "一.md"], sweep.Files.Select(file => file.Where.Path));
        Assert.Equal("NO-007", sweep.Files[1].Lines[0].Hit!.Replaced(sweep.Query, sweep.Filler));
        sweep.Drop(sweep.Files[1].Lines[1], sweep.Files[1]);
        // 正开着的那一篇，没存的字先存好，再跟着变。
        await sweep.Open(sweep.Files[0], sweep.Files[0].Lines[0]);
        await window.Seat();
        Assert.Equal("二.txt~", Row(window.Model.Tabs));
        Assert.Equal([new Span(0, 6)], window.Editor!.Carets.Ranges);
        await sweep.ReplaceAll();
        Assert.Equal((2, 2), (sweep.Report!.Count, sweep.Report.Files.Count));
        Assert.Equal(("NO-007 id-003\nID-042\n", "NO-100\n", "ID-200\n"), (desk.Folder.Text("一.md"), desk.Folder.Text("二.txt"), desk.Folder.Text("归档/三.md")));
        await Handy.Until(() => Task.FromResult(window.Editor.Draft.Text == "NO-100\n"), "开着的跟着变");
        await sweep.Undo();
        Handy.Same(files, desk.Folder.All());
        // 照字面没有的，按意思分开写的词再找。
        (sweep.Query, sweep.Only, sweep.IsReplacing) = (new Query("ID 042"), "", false);
        await sweep.Look();
        Assert.Equal(["一.md"], sweep.Files.Select(file => file.Where.Path));
        sweep.Query = new Query("(", IsRegex: true);
        await sweep.Look();
        Assert.Contains("没有配上", sweep.Failure);
        await window.Model.Quit();
    });

    [Fact]
    public void 太多了先停一半_接着找得到() => Loop.Run(async () =>
    {
        var desk = await Desk([.. Enumerable.Range(0, 4).Select(at => ($"{at}.txt", string.Concat(Enumerable.Repeat("茶\n", 3000))))]);
        var window = await Desktop(desk.Library);
        var sweep = window.Model.Side.Sweep;
        sweep.Query = new Query("茶");
        await sweep.Look();
        Assert.Equal((6000, true), (sweep.Count, sweep.IsPaused));
        while (sweep.IsPaused) await sweep.More();
        Assert.Equal(12_000, sweep.Count);
        // 接着打字，上一次的作废。
        sweep.Query = new Query("水");
        var first = sweep.Look();
        sweep.Query = new Query("茶\n茶");
        await sweep.Look();
        await first;
        Assert.Equal(6000, sweep.Count);
        await window.Model.Quit();
    });

    [Fact]
    public void 标签改名走同一条路() => Loop.Run(async () =>
    {
        var desk = await Desk(("一.md", "#项目 #项目/甲\n"));
        var window = await Desktop(desk.Library);
        await window.Model.Side.Sweep.RenameTag("项目", "#工程");
        Assert.Equal(("#工程 #工程/甲\n", "工程", 2), (desk.Folder.Text("一.md"), window.Model.Side.Tag, window.Model.Side.Sweep.Report!.Count));
        await window.Model.Side.Sweep.Undo();
        Assert.Equal("#项目 #项目/甲\n", desk.Folder.Text("一.md"));
        await window.Model.Quit();
    });
}
