using Xunit;

namespace Markio.Tests.Library;

/// <summary>断了的接回来：改地址、换密码、重新指文件夹。编号和以前的版本都还在。</summary>
public class ReconnectTests : LibraryBench
{
    private static readonly Origin.WebDav Home = new(FakeDav.Address, "小陈"), Moved = new("https://xin.example/dav/笔记", "小陈");

    /// <summary>按主机名分给两台服务器。</summary>
    private sealed class Two(FakeDav old, FakeDav fresh) : ITransport
    {
        public FakeDav Old => old;
        public FakeDav New => fresh;
        public Func<HttpAsk, CancellationToken, Task> Before { get; set; } = (_, _) => Task.CompletedTask;

        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            await Before(ask, cancel);
            return await (ask.Url.Host == "xin.example" ? fresh : old).Send(ask, cancel);
        }
    }

    private sealed record Kit(Scratch Home, Two Servers, Secrets Secrets, FileLibrary Library, PlaceId Place)
    {
        public Desk Desk => new(Library, Place, Home, Home);
        public Task Refresh() => Library.Refresh(Place);
        public Task<PlaceStatus> Status() => Library.Status(Place);
    }

    private async Task<Kit> Connect(params (string Path, string Text)[] files)
    {
        var (home, servers, secrets) = (Scratch(), new Two(new FakeDav(), new FakeDav()), new Secrets());
        foreach (var (path, text) in files) servers.Old.Put(text, path);
        var library = Library(home, secrets, servers);
        var place = (await library.AddRemote("家里", Home, "密码")).Id;
        await library.Refresh(place);
        return new Kit(home, servers, secrets, library, place);
    }

    [Fact]
    public async Task 换了密码接着用()
    {
        var kit = await Connect(("茶.md", "春茶"), ("酒.md", "黄酒"));
        await kit.Desk.Edit("茶.md", "春茶一两");
        var id = await kit.Desk.Id("茶.md");
        kit.Servers.Old.Password = "新密码";
        await Refuses(kit.Refresh);
        Assert.True((await kit.Status()).NeedsYou());

        // 填错了的不记，也不动原来的。
        var secrets = new Dictionary<string, string>(kit.Secrets.All);
        foreach (var wrong in (string[])["错的", ""]) Assert.Equal("账号或密码不对", (await Refuses(() => kit.Library.Reconnect(kit.Place, Home, wrong))).Message);
        Assert.Equal(secrets, kit.Secrets.All);

        // 假服务器认的是它自己的密码，客户端发的也要跟着换。
        await kit.Library.Reconnect(kit.Place, Home, "新密码");
        var status = await kit.Status();
        Assert.Null(status.Trouble);
        Assert.False(status.NeedsYou());
        Assert.NotNull(status.LastSynced);
        await kit.Refresh();
        Handy.Same(new Dictionary<string, string> { ["茶.md"] = "春茶一两", ["酒.md"] = "黄酒" }, kit.Servers.Old.All);
        Assert.Equal(id, await kit.Desk.Id("茶.md"));
        Assert.Equal(["春茶"], (await kit.Library.History(id)).Select(one => one.Text));
        Assert.Single(await kit.Library.Places());
    }

    [Fact]
    public async Task 换了地址两边重新对一遍谁也不删()
    {
        var kit = await Connect(("茶.md", "春茶"), ("酒.md", "黄酒"), ("旧的.md", "只有旧的那边有"));
        var id = await kit.Desk.Id("茶.md");
        kit.Servers.New.Put("春茶", "茶.md");
        kit.Servers.New.Put("只有新的那边有", "新的.md");
        // 密码空着就是没换。
        await kit.Library.Reconnect(kit.Place, Moved, "");
        // 还没和新的那边同步过。
        Assert.Null((await kit.Status()).LastSynced);
        kit.Servers.Old.ForgetRequests();
        await kit.Refresh();
        var all = new Dictionary<string, string> { ["茶.md"] = "春茶", ["酒.md"] = "黄酒", ["旧的.md"] = "只有旧的那边有", ["新的.md"] = "只有新的那边有" };
        Handy.Same(all, kit.Servers.New.All);
        Assert.Equal(all.Keys.Order(Paths.Sorting), await kit.Desk.All());
        Assert.Equal(id, await kit.Desk.Id("茶.md"));
        Assert.Empty(kit.Servers.Old.Requests);
        Assert.Equal(3, kit.Servers.Old.All.Count);
        Assert.Equal(Moved, Assert.Single(await kit.Library.Places()).Origin);

        // 重开以后还是新的地址。
        await kit.Library.DisposeAsync();
        var again = Library(kit.Home, kit.Secrets, kit.Servers);
        kit.Servers.New.Put("又一篇", "又.md");
        await again.Refresh(kit.Place);
        Assert.Equal(5, (await again.Docs()).Count);
    }

    [Fact]
    public async Task 正同步着的时候换不会两边混着写()
    {
        var (gate, reached, servers) = (new TaskCompletionSource(), new TaskCompletionSource(), new Two(new FakeDav(), new FakeDav()));
        for (var at = 1; at <= 20; at++) servers.Old.Put($"第 {at} 篇", $"{at}.md");
        servers.Before = async (ask, cancel) =>
        {
            if (ask.Method != "GET" || ask.Url.Host == "xin.example" || !ask.Url.AbsolutePath.EndsWith("/7.md")) return;
            reached.TrySetResult();
            await gate.Task.WaitAsync(cancel);
        };
        var library = Library(Scratch(), transport: servers);
        var place = (await library.AddRemote("家里", Home, "密码")).Id;
        var syncing = library.Refresh(place);
        await reached.Task;
        // 停得下来，不用等那一个取完。
        await library.Reconnect(place, Moved, null);
        await Assert.ThrowsAsync<Trouble>(() => syncing);
        await library.Refresh(place);
        var taken = (await library.Docs()).Select(card => card.Path).ToHashSet();
        Assert.Equal(taken.Order(Paths.Sorting), servers.New.All.Keys.Order(Paths.Sorting));
        Assert.DoesNotContain("7.md", taken);
        Assert.Equal(20, servers.Old.All.Count);
        gate.SetResult();
    }

    [Fact]
    public async Task 接不上的说得清楚也什么都不动()
    {
        var kit = await Connect(("茶.md", "春茶"));
        var other = (await kit.Library.AddRemote("另一处", Moved, "密码")).Id;
        var own = (await kit.Library.AddOwn("随手记")).Id;
        Assert.Equal("已经连着了，就是“另一处”", (await Refuses(() => kit.Library.Reconnect(kit.Place, Moved, ""))).Message);
        foreach (var address in (string[])["", "nas", "https://chen:mima@nas.example/dav/笔记"])
        {
            Assert.Equal(TroubleCode.BadServer, (await Refuses(() => kit.Library.Reconnect(kit.Place, Home with { Address = address }, ""))).Code);
        }
        await Refuses(() => kit.Library.Reconnect(own, Home, "密码"));
        await Refuses(() => kit.Library.Reconnect(kit.Place, new Origin.Own(), "密码"));
        await kit.Library.Remove(other);
        kit.Servers.New.Plan = _ => new Fault.Lost();
        Assert.Equal(TroubleCode.Offline, (await Refuses(() => kit.Library.Reconnect(kit.Place, Moved, ""))).Code);
        Assert.Equal(Home, (await kit.Library.Places())[0].Origin);
        await kit.Desk.Edit("茶.md", "秋茶");
        await kit.Refresh();
        Assert.Equal("秋茶", kit.Servers.Old.All["茶.md"]);
    }

    [Fact]
    public async Task 只看不改的重新连上也不往里写()
    {
        var kit = await Connect(("茶.md", "春茶"));
        await kit.Library.SetReadOnly(kit.Place, true);
        kit.Servers.Old.ForgetRequests();
        await kit.Library.Reconnect(kit.Place, Home, "密码");
        await kit.Refresh();
        Assert.NotEmpty(kit.Servers.Old.Requests);
        Assert.All(kit.Servers.Old.Requests, ask => Assert.Contains(ask.Method, (string[])["GET", "HEAD", "PROPFIND"]));
        Assert.True(Assert.Single(await kit.Library.Places()).IsReadOnly);
        // 以后能写了，要重新试过对面会什么。
        await kit.Library.SetReadOnly(kit.Place, false);
        await kit.Desk.Edit("茶.md", "秋茶");
        await kit.Refresh();
        Assert.Equal("秋茶", kit.Servers.Old.All["茶.md"]);
    }

    // 用户选的文件夹

    [Fact]
    public async Task 文件夹挪了地方重新指给它()
    {
        var desk = await Desk(("读书/茶.md", "春茶"), ("酒.md", "黄酒"), ("图.png", "图"));
        await desk.Edit("读书/茶.md", "春茶一两");
        var before = await desk.Card("读书/茶.md");
        var goal = Scratch();
        Directory.CreateDirectory(goal.File("笔记"));
        foreach (var name in (string[])["读书", "酒.md", "图.png"]) Directory.Move(desk.Folder.File(name), goal.File($"笔记/{name}"));
        Directory.Move(desk.Folder.Root, desk.Home.File("原来的"));
        await Refuses(() => desk.Library.Refresh(desk.Place));
        Assert.True((await desk.Library.Status(desk.Place)).NeedsYou());

        var path = goal.File("笔记");
        Assert.Equal(new Overlap(2, 2), await desk.Library.Overlap(desk.Place, path));
        await desk.Library.Relocate(desk.Place, path);
        Assert.False((await desk.Library.Status(desk.Place)).NeedsYou());
        await desk.Library.Refresh(desk.Place);
        Assert.Equal(["读书/茶.md", "酒.md"], await desk.All());
        var now = await desk.Card("读书/茶.md");
        Assert.Equal((before.Id, before.Modified), (now.Id, now.Modified));
        Assert.Equal(["春茶"], (await desk.Library.History(before.Id)).Select(one => one.Text));
        await desk.Edit("酒.md", "白酒");
        Assert.Equal("白酒", goal.Text("笔记/酒.md"));
        var place = Assert.Single(await desk.Library.Places());
        Assert.Equal((new Origin.Folder(path), "资料"), (place.Origin, place.Name));
        Directory.CreateDirectory(desk.Folder.Root);
    }

    [Fact]
    public async Task 指错了先看得出来()
    {
        var desk = await Desk([.. Enumerable.Range(1, 6).Select(at => ($"日记/{at}.md", $"第 {at} 天"))]);
        var wrong = Scratch();
        wrong.Put("别的", "日记/1.md");
        wrong.Put("别的", "2.md");
        var found = await desk.Library.Overlap(desk.Place, wrong.Root);
        Assert.Equal((new Overlap(1, 6), true), (found, found.IsDoubtful));
        // 正好一半不算，原来就没有文档的指哪里都行。
        Assert.False(new Overlap(3, 6).IsDoubtful);
        Assert.False(new Overlap(0, 0).IsDoubtful);
        // 只是看看，什么都不动。
        Assert.Equal(6, (await desk.All()).Count);
        Assert.Equal(TroubleCode.NotFound, (await Refuses(() => desk.Library.Overlap(desk.Place, wrong.File("没有")))).Code);
    }

    [Fact]
    public async Task 不能指到别处正用着的文件夹()
    {
        var desk = await Desk(("茶.md", "春茶"));
        var other = Scratch();
        other.Put("别的", "里面/甲.md");
        await desk.Library.AddFolder(other.Root, "另一处");
        foreach (var path in (string[])[other.Root, other.File("里面")]) Assert.Equal(TroubleCode.Exists, (await Refuses(() => desk.Library.Relocate(desk.Place, path))).Code);
        await Refuses(() => desk.Library.Relocate(desk.Place, other.File("没有")));
        var own = (await desk.Library.AddOwn("随手记")).Id;
        await Refuses(() => desk.Library.Relocate(own, Scratch().Root));
        Assert.Equal("春茶", (await desk.Library.Open(await desk.Id("茶.md"))).Text);
        // 盘拔了又插上的，选的还是原来那个。
        await desk.Library.Relocate(desk.Place, desk.Folder.Root);
        Assert.Equal("春茶", (await desk.Library.Open(await desk.Id("茶.md"))).Text);
    }

    [Fact]
    public async Task 开着的时候换过去接着看新的()
    {
        var (old, fresh) = (Scratch(), Scratch());
        old.Put("春茶", "茶.md");
        fresh.Put("春茶", "茶.md");
        var library = Library(Scratch(), pace: Still with { Look = TimeSpan.FromMilliseconds(50), LookBlindly = TimeSpan.FromMilliseconds(50) });
        var place = (await library.AddFolder(old.Root, "资料")).Id;
        library.Start();
        await Handy.Until(async () => (await library.Docs()).Count == 1);
        await library.Relocate(place, fresh.Root);
        fresh.Put("黄酒", "酒.md");
        old.Put("旧地方的", "旧.md");
        await Handy.Until(async () => (await library.Docs()).Count == 2);
        await Task.Delay(300);
        Assert.Equal(["茶.md", "酒.md"], (await library.Docs()).Select(card => card.Path).Order(Paths.Sorting));
        Assert.Equal(fresh.Root, await library.Location(place));
    }
}
