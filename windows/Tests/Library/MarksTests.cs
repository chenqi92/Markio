using System.Text.Json;
using System.Text.Json.Nodes;
using Markio.Tests.Text;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>收藏、最近打开、上次开着什么、以前的版本留哪些。</summary>
public class MarksTests : LibraryBench
{
    private async Task<FileLibrary> Again(Desk desk)
    {
        await desk.Library.DisposeAsync();
        return Library(desk.Home);
    }

    [Fact]
    public async Task 收藏跟着改名走()
    {
        var desk = await Desk(("茶/绿茶.md", "嫩\n"), ("茶/云南/普洱.md", "熟\n"), ("a.csv", "1\n"));
        var library = desk.Library;
        foreach (var path in (string[])["茶/绿茶.md", "茶/云南", "a.csv"]) await library.SetStar(true, path, desk.Place);
        Assert.Equal([("绿茶", false), ("云南", true), ("a.csv", false)], (await library.Stars()).Select(star => (star.Name, star.IsFolder)));
        await library.SetStar(true, "a.csv", desk.Place);
        await library.Move("茶/绿茶.md", "绿茶.md", desk.Place);
        await library.MoveFolder("茶", "好茶", desk.Place);
        await Are(library, "绿茶.md", "好茶/云南", "a.csv");
        // 在别处改了名的文件也跟得上。应用被杀掉也还在。
        File.Move(desk.Folder.File("绿茶.md"), desk.Folder.File("新茶.md"));
        await library.Refresh(desk.Place);
        await Are(library, "新茶.md", "好茶/云南", "a.csv");
        library = await Again(desk);
        await Are(library, "新茶.md", "好茶/云南", "a.csv");
        await library.SetStar(false, "新茶.md", desk.Place);
        // 扔掉的不列，还原了又在。
        await library.Trash("a.csv", desk.Place);
        await library.Refresh(desk.Place);
        await Are(library, "好茶/云南");
        await library.Restore(Assert.Single(await library.Binned()));
        await Are(library, "好茶/云南", "a.csv");

        static async Task Are(FileLibrary library, params string[] paths) => Assert.Equal(paths, (await library.Stars()).Select(star => star.Path));
    }

    [Fact]
    public async Task 最近打开的里外都算()
    {
        var (desk, away) = (await Desk(("一.md", "# 标题\n"), ("二.txt", "2\n"), ("三.md", "3\n")), Scratch());
        away.Put("外\n", "外.md");
        var (library, one) = (desk.Library, await desk.Id("一.md"));
        await library.Open(one);
        await library.Open("二.txt", desk.Place);
        await library.OpenFile(away.File("外.md"));
        // 换掉正开着的那份不算打开。
        await library.Open(one, isQuiet: true);
        Assert.Equal([("外", null), ("二.txt", desk.Place), ("一", desk.Place)], (await library.Recents()).Select(it => (it.Name, it.Place)));
        Assert.Equal(away.File("外.md"), (await library.Recents())[0].Path);
        await library.Open(one);
        await library.Move(one, "茶/甲.md");
        var recents = await library.Recents();
        Assert.Equal((one, "茶/甲.md"), (recents[0].Id, recents[0].Path));
        library = await Again(desk);
        Assert.Equal(recents.Select(it => it.Id), (await library.Recents()).Select(it => it.Id));
        // 不在了的不列。
        await library.Trash(one);
        await library.Refresh(desk.Place);
        Assert.Equal(["外", "二.txt"], (await library.Recents()).Select(it => it.Name));
        await library.ForgetRecent(recents[1].Id);
        Assert.Equal(["二.txt"], (await library.Recents()).Select(it => it.Name));
        await library.ForgetRecent();
        Assert.Empty(await library.Recents());
    }

    [Fact]
    public async Task 最多五十个外面的不把里面的挤掉()
    {
        var (desk, away) = (await Desk([.. Enumerable.Range(0, 55).Select(at => ($"{at}.md", $"{at}\n"))]), Scratch());
        away.Put("外\n", "外.md");
        var loose = (await desk.Library.OpenFile(away.File("外.md"))).Id;
        foreach (var card in await desk.Library.Docs()) await desk.Library.Open(card.Id);
        Assert.Equal(50, (await desk.Library.Recents()).Count);
        // 被挤出去的外面的文件，记着的编号还打得开。
        Assert.Equal("外\n", (await (await Again(desk)).Open(loose)).Text);
    }

    [Fact]
    public async Task 坏了的当没有()
    {
        var home = Scratch();
        foreach (var name in (string[])["recents", "stars", "session"]) home.Put("{不是", $"库/{name}.json");
        var library = Library(home);
        Assert.Empty(await library.Recents());
        Assert.Empty(await library.Stars());
        Assert.Null(await library.LastSession());
    }

    private static async Task<Session> Opened(Desk desk, params string[] paths)
    {
        var tabs = new List<Session.Tab>();
        foreach (var path in paths)
        {
            var id = (await desk.Library.Open(path, desk.Place)).Card.Id;
            tabs.Add(new Session.Tab(id, desk.Place, path) { View = ViewMode.Source, Select = [new Span(3, 5)], Top = 2, Folded = [0], IsPinned = path == paths[0] });
        }
        var side = new Session.SideState { View = SideView.Search, Width = 312, Open = [new Where(desk.Place, "茶")] };
        return new Session { Tabs = tabs, Current = tabs[^1].Doc, Closed = [tabs[0]], Side = side };
    }

    private static string Json(Session? session) => JsonSerializer.Serialize(session);

    [Fact]
    public async Task 开着什么关了再开还是那样()
    {
        var desk = await Desk(("一.md", "1\n"), ("茶/二.txt", "2\n"), ("三.md", "3\n"));
        var now = await Opened(desk, "一.md", "茶/二.txt", "三.md");
        await desk.Library.Remember(now);
        Assert.Equal(Json(now), Json(await desk.Library.LastSession()));
        // 一秒里写下去，应用被杀掉也不丢。
        await Handy.Until(() => Task.FromResult(desk.Home.Text("库/session.json") is not null), "写下去", 5);
        Assert.Contains("\"source\"", desk.Home.Text("库/session.json"));
        // 停下来的时候不等那一秒。
        now = now with { Side = now.Side with { Width = 280 } };
        await desk.Library.Remember(now);
        Assert.Equal(Json(now), Json(await (await Again(desk)).LastSession()));
    }

    [Fact]
    public async Task 改过名的跟着不在了的去掉()
    {
        var desk = await Desk(("一.md", "1\n"), ("二.txt", "2\n"), ("三.md", "3\n"));
        var now = await Opened(desk, "一.md", "二.txt", "三.md");
        await desk.Library.Remember(now);
        await desk.Library.Move("二.txt", "茶/乙.txt", desk.Place);
        await desk.Library.Trash("三.md", desk.Place);
        var last = await desk.Library.LastSession();
        Assert.Equal([(now.Tabs[0].Doc, "一.md"), (now.Tabs[1].Doc, "茶/乙.txt")], last!.Tabs.Select(tab => (tab.Doc, tab.Path)));
        // 当前那个没了，停在最后一个上。本来就停在书架的还停在书架。
        Assert.Equal(now.Tabs[1].Doc, last.Current);
        await desk.Library.Remember(now with { Current = null });
        Assert.Null((await desk.Library.LastSession())!.Current);
    }

    [Fact]
    public async Task 多写了不认识的也读得出来()
    {
        var home = Scratch();
        home.Put("""{"tabs2": 1, "Side": {"Width": 300, "以后加的": true}}""", "库/session.json");
        Assert.Equal(300, (await Library(home).LastSession())!.Side.Width);
    }

    // 以前的版本留哪些

    [Fact]
    public void 以前的版本几端一样的用例()
    {
        foreach (var item in Case.Load("history.json", "now", "versions", "kept"))
        {
            var all = ((JsonArray)item["versions"]!).Select((one, at) => new History.Kept(At(one![0]!), one[1]!.GetValue<long>() << 10, at)).ToList();
            var kept = History.Thin(all, At(item["now"]!)).Select(one => one.Date.ToUnixTimeSeconds()).Order();
            Assert.Equal((item.Name, item["kept"]!.ToJsonString()), (item.Name, $"[{string.Join(',', kept)}]"));
        }

        static DateTimeOffset At(JsonNode seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds.GetValue<long>());
    }

    [Fact]
    public void 大文件反复存涨不起来()
    {
        var (doc, small, start) = (Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        using var history = new History(Scratch().File("历史.sqlite"));
        // 3 MB 的，每分钟存一次，存了半小时。
        for (var at = 0; at < 30; at++) history.Keep(new string('茶', 1 << 20) + at, doc, start.AddMinutes(at));
        Assert.Equal(3, history.Versions(doc).Count);
        // 一次改了很多的，不管隔了多久都留。
        history.Keep(new string('酒', 1 << 20), doc, start.AddSeconds(1_795), always: true);
        Assert.Equal('酒', history.Versions(doc)[0].Text[0]);
        // 小的照旧，两分钟内每次都留。
        for (var at = 0; at < 5; at++) history.Keep($"茶 {at}", small, start.AddSeconds(at));
        Assert.Equal(5, history.Versions(small).Count);
    }
}
