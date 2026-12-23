using Xunit;

namespace Markio.Tests.Library;

/// <summary>从资料库这一层看同步：加来源、存密码、状态、等人确认。</summary>
public class PlaceSyncTests : LibraryBench
{
    private static readonly Origin Home = new Origin.WebDav(FakeDav.Address, "小陈");

    private sealed record Kit(Desk Desk, FakeDav Server, Secrets Secrets)
    {
        public FileLibrary Library => Desk.Library;
        public PlaceId Place => Desk.Place;
        public Task Refresh() => Library.Refresh(Place);
        public Task<PlaceStatus> Status() => Library.Status(Place);
    }

    private async Task<Kit> Connect(params (string Path, string Text)[] files)
    {
        var (home, server, secrets) = (Scratch(), new FakeDav(), new Secrets());
        foreach (var (path, text) in files) server.Put(text, path);
        var library = Library(home, secrets, server);
        var place = (await library.AddRemote("家里", Home, "密码")).Id;
        await library.Refresh(place);
        return new Kit(new Desk(library, place, home, home), server, secrets);
    }

    private static (string, string)[] Eight => [.. Enumerable.Range(0, 8).Select(at => ($"{at}.md", $"第 {at} 篇"))];

    [Fact]
    public async Task 连上取下来改了传回去()
    {
        var kit = await Connect(("日记/一.md", "春茶"));
        Assert.Equal("春茶", (await kit.Library.Open(await kit.Desk.Id("日记/一.md"))).Text);
        await kit.Desk.Edit("日记/一.md", "春茶一两");
        await kit.Library.Create(kit.Place, "日记", "二", "黄酒");
        await kit.Library.Attach([1, 2], "图.png", "日记/附件", kit.Place);
        await kit.Refresh();
        Handy.Same(new Dictionary<string, string> { ["日记/一.md"] = "春茶一两", ["日记/二.md"] = "黄酒", ["日记/附件/图.png"] = "\u0001\u0002" }, kit.Server.All);
        Assert.Empty(kit.Server.Leftovers);
        Assert.True(await kit.Status() is { Trouble: null, LastSynced: not null, IsSyncing: false, IsIndexing: false });
    }

    [Fact]
    public async Task 对面改了开着的那篇会知道()
    {
        var kit = await Connect(("一.md", "春茶\n"));
        var id = await kit.Desk.Id("一.md");
        var old = await kit.Library.Open(id);
        var heard = Listen(kit.Library);
        kit.Server.Put("春茶\n黄酒\n", "一.md");
        await kit.Refresh();
        await Handy.Until(() => Task.FromResult(heard(new LibraryEvent.Incoming(id))));
        var changed = Assert.IsType<SaveResult.ChangedOnDisk>(await kit.Library.Save(id, "春茶\n绿茶\n", old.Version));
        Assert.Equal("春茶\n黄酒\n", changed.Text);
        Assert.Single(await kit.Library.Search("黄酒"));
        // 被换下来的那一份在历史里。
        Assert.Equal(["春茶\n"], (await kit.Library.History(id)).Select(one => one.Text));
    }

    [Fact]
    public async Task 应用里删的改名的不用再问()
    {
        var kit = await Connect(Eight);
        for (var at = 0; at < 6; at++) await kit.Library.Trash(await kit.Desk.Id($"{at}.md"));
        await kit.Library.Move(await kit.Desk.Id("6.md"), "新的/六.md");
        await kit.Refresh();
        Assert.Equal([], (await kit.Status()).Held);
        Handy.Same(new Dictionary<string, string> { ["新的/六.md"] = "第 6 篇", ["7.md"] = "第 7 篇" }, kit.Server.All);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 对面少了一大批先问人(bool isGone)
    {
        var kit = await Connect(Eight);
        for (var at = 0; at < 6; at++) kit.Server.Delete($"{at}.md");
        await kit.Refresh();
        Assert.Equal(6, (await kit.Status()).Held.Count);
        Assert.Equal(8, (await kit.Library.Docs()).Count);
        await kit.Library.AnswerHeld(kit.Place, isGone);
        Assert.Equal([], (await kit.Status()).Held);
        Assert.Equal(isGone ? (2, 2, 6) : (8, 8, 0), ((await kit.Library.Docs()).Count, kit.Server.All.Count, (await kit.Library.Trashed(kit.Place)).Count));
    }

    [Fact]
    public async Task 登录失效说得清楚也不动文件()
    {
        var kit = await Connect(("一.md", "春茶"));
        kit.Server.Password = "换了";
        Assert.Equal(TroubleCode.BadCredentials, (await Refuses(kit.Refresh)).Code);
        Assert.Equal("账号或密码不对", (await kit.Status()).Trouble);
        Assert.Single(await kit.Library.Docs());
        kit.Server.Password = "密码";
        await kit.Refresh();
        Assert.Null((await kit.Status()).Trouble);
    }

    [Fact]
    public async Task 连不上的不加进来()
    {
        var (server, secrets) = (new FakeDav(), new Secrets());
        var library = Library(Scratch(), secrets, server);
        Assert.Equal("账号或密码不对", (await Refuses(() => library.AddRemote("家里", Home, "错的"))).Message);
        // 密码混在地址里的不收，会留在名单里。
        Assert.Equal(TroubleCode.BadServer, (await Refuses(() => library.AddRemote("家里", new Origin.WebDav("https://chen:mima@nas.example/dav/", "小陈"), "密码"))).Code);
        Assert.Equal(TroubleCode.BadServer, (await Refuses(() => library.AddRemote("家里", new Origin.WebDav("nas.example", "小陈"), "密码"))).Code);
        Assert.Empty(await library.Places());
        Assert.Empty(secrets.All);
        await library.AddRemote("家里", Home, "密码");
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => library.AddRemote("又一个", Home, "密码"))).Code);
        Assert.Single(await library.Places());
    }

    [Fact]
    public async Task 密码只在密码库里()
    {
        const string password = "qiaokeli2026";
        var (home, server, secrets) = (Scratch(), new FakeDav(), new Secrets());
        server.Password = password;
        // 这台假服务器只认它自己的密码，所以线上要换一下。
        var library = Library(home, secrets, server);
        var place = await library.AddRemote("家里", Home, password);
        await library.Create(place.Id, "", "一", "春茶");
        await library.Refresh(place.Id);
        server.Password = "换了";
        Assert.DoesNotContain("qiaokeli", (await Refuses(() => library.Refresh(place.Id))).ToString());
        Assert.Contains(password, secrets.All.Values);
        await library.Stop();
        var files = Directory.GetFiles(home.Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 });
        Assert.True(files.Length > 5);
        foreach (var file in files)
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var data = new MemoryStream();
            await stream.CopyToAsync(data);
            Assert.Equal(-1, data.ToArray().AsSpan().IndexOf("qiaokeli"u8));
        }
        await library.Remove(place.Id);
        Assert.Empty(secrets.All);
    }

    [Fact]
    public async Task 断开再连上没传出去的字还在()
    {
        var kit = await Connect(("一.md", "春茶"));
        var id = await kit.Desk.Id("一.md");
        await kit.Desk.Edit("一.md", "春茶一两");
        await kit.Library.Remove(kit.Place);
        Assert.Equal("春茶", Assert.Single(kit.Server.All).Value);
        var again = await kit.Library.AddRemote("家里", Home, "密码");
        await kit.Library.Refresh(again.Id);
        Assert.Equal("春茶一两", Assert.Single(kit.Server.All).Value);
        Assert.Equal(id, await kit.Desk.Id("一.md"));
    }

    [Fact]
    public async Task 只看不改的只取不传()
    {
        var kit = await Connect(("一.md", "春茶"));
        await kit.Library.SetReadOnly(kit.Place, true);
        kit.Server.ForgetRequests();
        kit.Server.Put("秋茶", "一.md");
        await kit.Refresh();
        Assert.Equal("秋茶", (await kit.Library.Open(await kit.Desk.Id("一.md"))).Text);
        Assert.All(kit.Server.Requests, ask => Assert.Contains(ask.Method, (string[])["GET", "PROPFIND", "HEAD"]));
    }

    [Fact]
    public async Task 开着的时候写完自己会传()
    {
        var server = new FakeDav();
        var library = Library(Scratch(), transport: server, pace: new() { Sync = TimeSpan.FromMilliseconds(200), Settle = TimeSpan.FromMilliseconds(20) });
        var place = await library.AddRemote("家里", Home, "密码");
        library.Start();
        await library.Create(place.Id, "", "一", "春茶");
        await Handy.Until(() => Task.FromResult(server.All.GetValueOrDefault("一.md") == "春茶"), "传上去");
        server.Put("黄酒", "二.md");
        await Handy.Until(async () => (await library.Docs()).Count == 2, "取下来");
        await library.Stop();
        var before = server.Requests.Count;
        await Task.Delay(500);
        // 停了就真的停了。
        Assert.Equal(before, server.Requests.Count);
    }

    [Fact]
    public async Task 挡不住同时写的服务器写完会自己回头看()
    {
        var server = new FakeDav(Careless);
        var library = Library(Scratch(), transport: server, pace: Still with { Settle = TimeSpan.FromMilliseconds(20), Recheck = TimeSpan.FromMilliseconds(200) });
        var place = await library.AddRemote("家里", Home, "密码");
        // 停了再开也一样。
        foreach (var name in (string[])["一", "二"])
        {
            library.Start();
            await library.Create(place.Id, "", name, name);
            await Handy.Until(() => Task.FromResult(server.All.GetValueOrDefault($"{name}.md") == name), "传上去");
            // 正好被没看见的人盖掉了，谁也没再动过。
            server.Put($"别人的{name}", $"{name}.md");
            await Handy.Until(() => Task.FromResult(server.All[$"{name}.md"].Split('\n').Contains(name)), "补回去");
            Assert.Contains($"别人的{name}", server.All[$"{name}.md"]);
            await library.Stop();
        }
    }
}
