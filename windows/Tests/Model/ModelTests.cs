using Markio.Tests.Library;
using Markio.Tests.Writing;
using Xunit;

namespace Markio.Tests.Model;

public class ModelTests : DesktopBench
{
    [Theory]
    [InlineData("2026-12-23T10:00:30+08:00", "刚刚")]
    [InlineData("2026-12-23T09:48:00+08:00", "13 分钟前")]
    [InlineData("2026-12-23T07:05:00+08:00", "今天 07:05")]
    [InlineData("2026-12-22T23:59:00+08:00", "昨天")]
    [InlineData("2026-12-19T12:00:00+08:00", "周六")]
    [InlineData("2026-03-02T12:00:00+08:00", "3月2日")]
    [InlineData("2025-12-31T12:00:00+08:00", "2025年12月31日")]
    public void 时间说得像人话(string date, string want) =>
        Assert.Equal(want, DateTimeOffset.Parse(date).Short(DateTimeOffset.Parse("2026-12-23T10:01:00+08:00"), TimeZoneInfo.CreateCustomTimeZone("八区", TimeSpan.FromHours(8), null, null)));

    [Theory]
    [InlineData("帮助中心", "帮助\n中心")]
    [InlineData("茶与水", "茶与水")]
    [InlineData("家里的网络", "家里的\n网络")]
    [InlineData("Travel notes", "Travel\nnotes")]
    [InlineData("", "")]
    public void 封面上的书名几行差不多长(string name, string want) => Assert.Equal(want, new Book("a", default!, "", name, 1, 0).Lines(74.0 / 19));

    [Fact]
    public void 第一次打开就有地方写() => Loop.Run(async () =>
    {
        var home = Scratch();
        var model = new AppModel(Library(home), new Memory());
        await model.Begin();
        Assert.True(model.IsLoaded);
        Assert.Single(model.Places);
        Assert.Single(model.Docs);
        await model.Today();
        Assert.NotNull(model.Doc);
        var today = model.Card(model.Doc.Value)!;
        Assert.StartsWith("日记/", today.Path);
        // 再点一次还是同一篇。
        model.Doc = null;
        await model.Today();
        Assert.Equal(today.Id, model.Doc);
        Assert.Equal(2, model.Docs.Count);
    });

    /// <summary>说不清是什么的错多半是程序自己的毛病，除了告诉人，还要记下来。</summary>
    [Fact]
    public void 没料到的错记下来() => Loop.Run(async () =>
    {
        var model = new AppModel(Library(Scratch()), new Memory());
        var (told, noted) = (new List<string>(), new List<Exception>());
        model.Troubled += told.Add;
        model.Baffled += noted.Add;
        await model.Attempt(() => throw new Trouble(TroubleCode.Offline, "连不上"));
        Assert.Empty(noted);
        await model.Attempt(() => throw new InvalidOperationException("坏了"));
        Assert.Equal("坏了", Assert.Single(noted).Message);
        Assert.Equal(2, told.Count);
    });

    /// <summary>重新取一遍是自己做的，没有人等着它，画坏了也得有人知道。</summary>
    [Fact]
    public void 界面自己出的错也不吞掉() => Loop.Run(async () =>
    {
        var desk = await Desk(("单.md", "一"));
        var model = new AppModel(desk.Library, new Memory());
        await model.Refresh();
        var noted = new List<string>();
        model.Baffled += error => noted.Add(error.Message);
        model.Changed += () => throw new InvalidOperationException("画坏了");
        await desk.Library.Create(desk.Place, "", "二", "二");
        await Handy.Until(() => Task.FromResult(noted.Count > 0), "说出来");
        noted.Clear();
        model.Run(() => Task.CompletedTask);
        await Handy.Until(() => Task.FromResult(noted.Count > 0), "点了一下以后也说出来");
        noted.Clear();
        model.Section = new Section.OfTag("没有");
        await Handy.Until(() => Task.FromResult(noted.Count > 0), "取标签以后也说出来");
    });

    /// <summary>列表和正文并排着，关了这一篇会自己摆出下一篇。正断开的那一处，不许又把它里面的摆出来。</summary>
    [Fact]
    public void 断开时不会又打开它里面的() => Loop.Run(async () =>
    {
        var desk = await Desk(("甲/一.md", "一"), ("甲/二.md", "二"));
        var other = Scratch();
        other.Put("三", "乙/三.md");
        File.SetLastWriteTimeUtc(other.File("乙/三.md"), DateTime.UtcNow.AddDays(-1));
        var kept = await desk.Library.AddFolder(other.Root, "别的");
        await desk.Library.Refresh(kept.Id);
        var model = new AppModel(desk.Library, new Memory()) { IsSplit = true };
        var (told, opened) = (new List<string>(), new List<DocId>());
        model.Troubled += told.Add;
        await model.Refresh();
        model.Moved += () =>
        {
            if (model.Doc is { } id) opened.Add(id);
            model.ShowFirst();
        };
        model.Changed += model.ShowFirst;
        var mine = model.Docs.Where(it => it.Place == desk.Place).Select(it => it.Id).ToHashSet();
        model.Section = Section.All.It;
        model.Show(mine.First());
        opened.Clear();
        await model.Remove(desk.Place);
        Assert.DoesNotContain(opened, mine.Contains);
        Assert.Equal(kept.Id, model.Card(model.Doc!.Value)?.Place);
        Assert.Empty(told);
    });

    [Fact]
    public void 正看着的那一处断开了就回书架() => Loop.Run(async () =>
    {
        var desk = await Desk(("甲/一.md", "一"), ("甲/二.md", "二"));
        var model = new AppModel(desk.Library, new Memory()) { IsSplit = true };
        await model.Refresh();
        model.Moved += model.ShowFirst;
        model.Section = new Section.OfPlace(desk.Place);
        Assert.NotNull(model.Doc);
        await model.Remove(desk.Place);
        Assert.Equal((Section.Shelf.It, null), (model.Section, model.Doc));
    });

    [Fact]
    public void 文集的颜色定了就不变() => Loop.Run(async () =>
    {
        var desk = await Desk(("甲/一.md", "一"), ("乙/二.md", "二"));
        var (memory, model) = (new Memory(), (AppModel)null!);
        model = new AppModel(desk.Library, memory);
        await model.Refresh();
        var before = model.Books.ToDictionary(it => it.Name, it => it.Color);
        Assert.Equal(2, before.Values.Distinct().Count());
        await desk.Library.Create(desk.Place, "丙", "三", "三");
        await model.Refresh();
        Assert.Equal(3, model.Books.Count);
        Assert.All(before, it => Assert.Equal(it.Value, model.Books.Single(book => book.Name == it.Key).Color));
    });

    [Fact]
    public void 在哪个文集里新建就放在哪里() => Loop.Run(async () =>
    {
        var desk = await Desk(("甲/一.md", "一"), ("乙/二.md", "二"));
        var model = new AppModel(desk.Library, new Memory());
        await model.Refresh();
        model.Section = new Section.OfBook(model.Books.Single(it => it.Name == "乙").Id);
        await model.NewDoc();
        Assert.StartsWith("乙/", model.Card(model.Doc!.Value)!.Path);
    });

    [Fact]
    public void 选了一栏先摆出第一篇() => Loop.Run(async () =>
    {
        var desk = await Desk(("甲/一.md", "一"), ("甲/二.md", "二"), ("乙/三.md", "三"));
        var model = new AppModel(desk.Library, new Memory()) { IsSplit = true };
        await model.Refresh();
        model.ShowFirst();
        Assert.Null(model.Doc);
        model.Section = new Section.OfBook(model.Books.Single(it => it.Name == "甲").Id);
        model.ShowFirst();
        var first = model.DocsOf(model.Section)[0];
        Assert.Equal(first.Id, model.Doc);

        // 扔掉正看着的，摆出来的是下一篇，不是它自己。
        model.Trash(first);
        model.ShowFirst();
        Assert.Equal(model.DocsOf(model.Section)[1].Id, model.Doc);

        // 并排着退一步就到书架，不会又把第一篇摆出来。
        Assert.True(model.Back());
        Assert.Equal((Section.Shelf.It, null), (model.Section, model.Doc));
        Assert.False(model.Back());
    });

    [Fact]
    public void 勾掉待办只改那一个字() => Loop.Run(async () =>
    {
        var desk = await Desk(("单.md", "- [ ] 一\n- [ ] 二\n"));
        var model = new AppModel(desk.Library, new Memory());
        await model.Refresh();
        var todos = await desk.Library.Todos();
        await model.Complete(todos.Single(it => it.Text == "二"));
        await Handy.Until(() => Task.FromResult(desk.Folder.Text("单.md") == "- [ ] 一\n- [x] 二\n"), "勾上");
    });

    [Fact]
    public void 只看不改的待办勾不动() => Loop.Run(async () =>
    {
        var desk = await Desk(("单.md", "- [ ] 一\n"));
        var model = new AppModel(desk.Library, new Memory());
        var told = new List<string>();
        model.Troubled += told.Add;
        await model.SetReadOnly(desk.Place, true);
        var todo = Assert.Single(await desk.Library.Todos());
        Assert.False(model.CanWrite(todo.Card));
        await model.Complete(todo);
        await Task.Delay(300);
        Assert.Equal("- [ ] 一\n", desk.Folder.Text("单.md"));
        Assert.Empty(told);
        await model.SetReadOnly(desk.Place, false);
        Assert.True(model.CanWrite(todo.Card));
    });

    [Fact]
    public void 新建放在能写的地方() => Loop.Run(async () =>
    {
        var desk = await Desk(("甲/一.md", "一"));
        var model = new AppModel(desk.Library, new Memory());
        var told = new List<string>();
        model.Troubled += told.Add;
        await model.Refresh();
        var book = new Section.OfBook(model.Books.Single().Id);
        Assert.True(model.CanCreate(book));
        var other = await desk.Library.AddOwn("随手记");
        await model.SetReadOnly(desk.Place, true);
        Assert.False(model.CanCreate(book));
        Assert.False(model.CanCreate(new Section.OfPlace(desk.Place)));
        Assert.True(model.CanCreate(new Section.OfPlace(other.Id)));
        Assert.True(model.CanCreate(Section.All.It));
        Assert.Equal([other.Id], model.Writable.Select(it => it.Id));

        // 正看着只看不改的，快捷键新建放进第一个能写的来源。
        foreach (var section in (Section[])[book, new Section.OfPlace(desk.Place)])
        {
            model.Section = section;
            await model.NewDoc();
            var card = model.Card(model.Doc!.Value)!;
            Assert.Equal((other.Id, ""), (card.Place, card.Folder));
        }
        Assert.Empty(told);

        await model.SetReadOnly(other.Id, true);
        Assert.False(model.CanCreate(Section.All.It));
        await model.NewDoc();
        await model.Today();
        Assert.Equal(["没有能写的来源，先添加一个文件夹", "没有能写的来源，先添加一个文件夹"], told);
    });

    [Fact]
    public void 标签的结果来了才显示() => Loop.Run(async () =>
    {
        var desk = await Desk(("甲.md", "#茶 春天"), ("乙.md", "#酒 冬天"), ("丙.md", "什么都没有"));
        var model = new AppModel(desk.Library, new Memory());
        await model.Begin();
        var (tea, wine) = (new Section.OfTag("茶"), new Section.OfTag("酒"));
        List<string> Names(Section section) => [.. model.DocsOf(section).Select(it => it.Path)];
        // 没取来以前空着，不先闪出全部文档，也不能说没有。
        model.Section = tea;
        Assert.Empty(Names(tea));
        Assert.False(model.IsReady(tea));
        Assert.True(model.IsReady(Section.All.It));
        await Handy.Until(() => Task.FromResult(model.IsReady(tea)), "取来");
        Assert.Equal(["甲.md"], Names(tea));

        model.Section = wine;
        Assert.Empty(Names(wine));
        await Handy.Until(() => Task.FromResult(model.IsReady(wine)), "取来另一个");
        Assert.Equal(["乙.md"], Names(wine));

        // 刷新的时候旧的一直在，到新的来。
        var seen = new List<int>();
        model.Changed += () => seen.Add(Names(wine).Count);
        await desk.Edit("丙.md", "#酒 也有了");
        await Handy.Until(() => Task.FromResult(Names(wine).Count == 2), "刷新");
        Assert.DoesNotContain(0, seen);
        // 离开又回来，先是上回的，再换成新的。
        model.Section = Section.All.It;
        await desk.Edit("甲.md", "#酒 改了主意");
        await model.Refresh();
        model.Section = wine;
        Assert.True(model.IsReady(wine));
        await Handy.Until(() => Task.FromResult(Names(wine).Count == 3), "再取一遍");
        // 没有这个标签的，取来了也是空的，这时候才能说没有。
        var none = new Section.OfTag("没有的");
        model.Section = none;
        await Handy.Until(() => Task.FromResult(model.IsReady(none)), "取来空的");
        Assert.Empty(Names(none));
    });

    [Fact]
    public void 没存进去的接着写原来的没了就另写一篇() => Loop.Run(async () =>
    {
        var desk = await Desk(("读书/茶.md", "春茶\n"), ("酒.md", "黄酒\n"));
        var model = new AppModel(desk.Library, new Memory());
        foreach (var path in (string[])["读书/茶.md", "酒.md"])
        {
            var opened = await desk.Library.Open(await desk.Id(path));
            await desk.Library.Keep(Rescue.Of(opened.Card, opened.Text + "又写的\n", opened.Text, opened.Version));
        }
        await model.Refresh();
        Assert.Equal(["酒", "茶"], model.Rescues.Select(model.NameOf));
        await model.Resume(model.Rescues[0]);
        Assert.Equal(await desk.Id("酒.md"), model.Doc);

        var tea = model.Rescues[1];
        await desk.Library.Remove(desk.Place);
        await model.Refresh();
        // 断开以后还列着，没有地方写就先不动。
        Assert.Equal(["酒", "茶"], model.Rescues.Select(model.NameOf));
        var told = new List<string>();
        model.Troubled += told.Add;
        await model.Resume(tea);
        Assert.Equal(["没有能写的来源，先添加一个文件夹"], told);
        var own = await desk.Library.AddOwn("随手记");
        await model.Refresh();
        await model.Resume(tea);
        var card = model.Card(model.Doc!.Value)!;
        Assert.Equal((own.Id, "茶.md"), (card.Place, card.Path));
        Assert.Equal("春茶\n又写的\n", (await desk.Library.Open(card.Id)).Text);
        Assert.Equal(["酒"], model.Rescues.Select(model.NameOf));
    });

    [Fact]
    public void 连点两下只另写一篇() => Loop.Run(async () =>
    {
        var desk = await Desk(("茶.md", "春茶\n"));
        var opened = await desk.Library.Open(await desk.Id("茶.md"));
        await desk.Library.Keep(Rescue.Of(opened.Card, "春茶一两\n", opened.Text, opened.Version));
        await desk.Library.Remove(desk.Place);
        await desk.Library.AddOwn("随手记");
        var model = new AppModel(desk.Library, new Memory());
        await model.Refresh();
        var one = Assert.Single(model.Rescues);
        await Task.WhenAll(model.Resume(one), model.Resume(one));
        Assert.Equal(["茶.md"], await desk.All());
        Assert.Equal(await desk.Id("茶.md"), model.Doc);
    });

    [Fact]
    public void 断开的时候正看着的让开() => Loop.Run(async () =>
    {
        var desk = await Desk(("甲/茶.md", "春茶"));
        var model = new AppModel(desk.Library, new Memory());
        await model.Refresh();
        var id = await desk.Id("甲/茶.md");
        (model.Section, model.Doc) = (new Section.OfBook(model.Books.Single().Id), id);
        var editor = await model.Edit(id, Skins.Page(), new EvenRuler());
        model.Moved += () =>
        {
            if (model.Doc is null) model.Finish(editor!.Close);
        };
        // 本机的文件夹没有要传的。
        Assert.Equal(0, await model.Unsent(desk.Place));
        await model.Remove(desk.Place);
        Assert.Equal((null, Section.Shelf.It), (model.Doc, model.Section));
        Assert.Empty(model.Places);
        Assert.Empty(model.Editors);
        Assert.True(File.Exists(desk.Folder.File("甲/茶.md")));
    });

    [Fact]
    public void 要人去修的来源列得出来() => Loop.Run(async () =>
    {
        var desk = await Desk(("茶.md", "春茶"));
        var model = new AppModel(desk.Library, new Memory());
        await model.Refresh();
        Assert.Empty(model.Broken);
        Directory.Move(desk.Folder.Root, desk.Folder.Root + "拔了");
        await Assert.ThrowsAsync<Trouble>(() => desk.Library.Refresh(desk.Place));
        await model.Refresh();
        Assert.Equal(desk.Place, Assert.Single(model.Broken).Id);
        // 名字只说一遍。
        Assert.Equal(2, model.Complaint(model.Broken.Single()).Split("资料").Length);
        Directory.Move(desk.Folder.Root + "拔了", desk.Folder.Root);
        await desk.Library.Refresh(desk.Place);
        await model.Refresh();
        Assert.Empty(model.Broken);
    });

    [Fact]
    public void 只看不改的来源不问合不上的留哪份() => Loop.Run(async () =>
    {
        var desk = await Desk(("茶.md", "春茶"));
        await desk.Library.SetAside(await desk.Id("茶.md"), "秋茶");
        var model = new AppModel(desk.Library, new Memory());
        await model.Refresh();
        Assert.Single(model.Clashes);
        await model.SetReadOnly(desk.Place, true);
        Assert.Empty(model.Clashes);
    });

    [Fact]
    public void 记得住也坏得起()
    {
        var home = Scratch();
        var file = home.File("设置/memory.json");
        _ = new SavedMemory(file) { Skin = "ink", Shade = Shade.Dark, Window = [1, 2, 800, 600] };
        var again = new SavedMemory(file);
        Assert.Equal(("ink", Shade.Dark), (again.Skin, again.Shade));
        Assert.Equal([1, 2, 800, 600], again.Window!);
        File.WriteAllText(file, "{坏了");
        Assert.Equal(Markio.Design.Skin.First, new SavedMemory(file).Skin);
    }
}
