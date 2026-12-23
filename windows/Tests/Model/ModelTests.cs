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
        model.Complete(todos.Single(it => it.Text == "二"));
        await Handy.Until(() => Task.FromResult(desk.Folder.Text("单.md") == "- [ ] 一\n- [x] 二\n"), "勾上");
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
