using System.Diagnostics;
using System.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>从资料库这一层看 OneDrive、Dropbox：点着挑文件夹、连上、换文件夹、歇一会儿、挂着等。</summary>
public class CloudPlaceTests : LibraryBench
{
    private const string Hidden = "xuqilingpaibunengloudao";

    private sealed record Kit(Desk Desk, FakeCloud Server, Secrets Secrets)
    {
        public FileLibrary Library => Desk.Library;
        public PlaceId Place => Desk.Place;
        public Task Refresh() => Library.Refresh(Place);
        public Task<PlaceStatus> Status() => Library.Status(Place);
        public int Count(Func<HttpAsk, bool> which) => Server.Requests.Count(which);
    }

    private FakeCloud Cloud(bool isOne) => Own(new FakeCloud(isOne));

    private static Origin Top(bool isOne) => isOne ? new Origin.OneDrive() : new Origin.Dropbox();

    private async Task<Kit> Connect(FakeCloud server, Pace? pace = null, ITransport? over = null)
    {
        var (home, secrets) = (Scratch(), new Secrets());
        var library = Library(home, secrets, over ?? server, pace);
        var place = (await library.AddRemote("网盘", server.Origin, server.Secret)).Id;
        await library.Refresh(place);
        return new Kit(new Desk(library, place, home, home), server, secrets);
    }

    // 连上

    [GitTheory, Clouds]
    public async Task 一层一层挑文件夹新建连上写了传回去再打开还在(bool isOne)
    {
        var server = Cloud(isOne);
        server.Put("春茶\n", "日记/一.md");
        var (home, secrets) = (Scratch(), new Secrets());
        var library = Library(home, secrets, server);
        var top = await library.Folders(Top(isOne), server.Secret);
        Assert.Equal(isOne ? ["别的", "笔记"] : ["笔记", "笔记本"], top.Select(folder => folder.Name));
        var notes = top.Single(folder => folder.Name == "笔记");
        // 只有文件夹，没有文件。
        Assert.Equal(["日记"], (await library.Folders(notes.Origin, server.Secret)).Select(folder => folder.Name));
        var made = await library.MakeFolder(" 新建的 ", notes.Origin, server.Secret);
        Assert.Equal("新建的", made.Name);
        var again = await Refuses(() => library.MakeFolder("新建的", notes.Origin, server.Secret));
        Assert.Equal((TroubleCode.Exists, "已经有“新建的”了"), (again.Code, again.Message));
        foreach (var name in (string[])["", isOne ? "a:b" : "a\\b", "a/b"]) Assert.Equal(TroubleCode.InvalidName, (await Refuses(() => library.MakeFolder(name, notes.Origin, server.Secret))).Code);
        Assert.Empty(await library.Folders(made.Origin, server.Secret));
        Assert.Equal(["新建的", "日记"], (await library.Folders(notes.Origin, server.Secret)).Select(folder => folder.Name));
        Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => library.Folders(Top(isOne), "错的"))).Code);
        Assert.Empty(await library.Places());

        var place = await library.AddRemote("网盘", notes.Origin, server.Secret);
        // 是谁的、是哪一个，连上以后都定下来写进名单。
        Assert.True(place.Origin is Origin.OneDrive { Path: "笔记" } one && one.Id == server.Folder || place.Origin is Origin.Dropbox { Path: "/笔记", Account: "小陈" });
        await library.Refresh(place.Id);
        var desk = new Desk(library, place.Id, home, home);
        await desk.Edit("日记/一.md", "春茶一两\n");
        await library.Create(place.Id, "日记", "二", "黄酒\n");
        await library.Attach([1, 2], "图.png", "日记/附件", place.Id);
        Assert.Equal(3, await library.Unsent(place.Id));
        await library.Refresh(place.Id);
        Assert.Equal(0, await library.Unsent(place.Id));
        Handy.Same(new Dictionary<string, string> { ["日记/一.md"] = "春茶一两\n", ["日记/二.md"] = "黄酒\n", ["日记/附件/图.png"] = "\u0001\u0002" }, server.All);
        Assert.Empty(server.Leftovers);
        Assert.Empty(server.Wrong);
        Assert.True(await library.Status(place.Id) is { Trouble: null, Until: null, LastSynced: not null, IsSyncing: false });
        Assert.Equal(TroubleCode.Exists, (await Refuses(() => library.AddRemote("又一个", notes.Origin, server.Secret))).Code);
        // 一直开着的，没有变化就只问一次；自己刚写过的先听它说一遍。
        await library.Refresh(place.Id);
        server.ForgetRequests();
        await library.Refresh(place.Id);
        Assert.True(server.IsList(Assert.Single(server.Requests)));
        await library.Stop();

        library = Library(home, secrets, server);
        Assert.Equal(place.Origin, Assert.Single(await library.Places()).Origin);
        server.ForgetRequests();
        await library.Refresh(place.Id);
        Assert.Single(server.Requests);
        Assert.Equal(2, (await library.Docs()).Count);
    }

    /// <summary>整个盘也行：连上以后换成它真的编号。</summary>
    [GitTheory, Clouds]
    public async Task 选最外面一层就是整个盘(bool isOne)
    {
        var server = Cloud(isOne);
        server.Put("春茶\n", "一.md");
        var library = Library(Scratch(), transport: server);
        var place = await library.AddRemote("网盘", Top(isOne), server.Secret);
        await library.Refresh(place.Id);
        if (isOne) Assert.Equal(new Origin.OneDrive("root!1"), place.Origin);
        Assert.Equal(isOne ? ["别的/无关.md", "笔记/一.md"] : ["笔记/一.md", "笔记本/无关.md"], (await library.Docs()).Select(card => card.Path).Order(StringComparer.Ordinal));
        await library.Create(place.Id, "笔记", "二", "黄酒\n");
        await library.Refresh(place.Id);
        Assert.Equal("黄酒\n", server.All["二.md"]);
    }

    /// <summary>换一个文件夹，不用重新登录：当成头一次连，两边合到一起，一篇都不删。没换成的还是老样子。</summary>
    [GitTheory, Clouds]
    public async Task 换个文件夹不用重新登录也不删(bool isOne)
    {
        var server = Cloud(isOne);
        for (var at = 0; at < 8; at++) server.Put($"第 {at} 篇\n", $"{at}.md");
        var kit = await Connect(server);
        var top = await kit.Library.Folders(Top(isOne), kit.Place);
        var made = await kit.Library.MakeFolder("搬到这里", top.Single(folder => folder.Name == "笔记").Origin, kit.Place);
        await kit.Library.Reconnect(kit.Place, made.Origin, null);
        await kit.Refresh();
        Assert.True(await kit.Status() is { Trouble: null, Held.Count: 0 });
        Assert.Equal(8, (await kit.Library.Docs()).Count);
        // 原来那里一篇没少，新的那里也都有了。
        Assert.Equal(16, server.All.Count);
        for (var at = 0; at < 8; at++) Assert.Equal((server.All[$"{at}.md"], $"第 {at} 篇\n"), (server.All[$"搬到这里/{at}.md"], server.All[$"{at}.md"]));
        Origin gone = isOne ? new Origin.OneDrive("I!999", "没有的") : new Origin.Dropbox("/没有的");
        Assert.Equal(TroubleCode.NotFound, (await Refuses(() => kit.Library.Reconnect(kit.Place, gone, null))).Code);
        // 没换成的还在新的那里。
        await kit.Library.Create(kit.Place, "", "九", "第九篇\n");
        await kit.Refresh();
        Assert.Equal("第九篇\n", server.All["搬到这里/九.md"]);
    }

    /// <summary>同一个位置，换了个账号登录：不是同一处，以前说好的都不算，不能当成东西全没了。</summary>
    [GitFact]
    public async Task 换了账号不是同一处()
    {
        var (server, other) = (Cloud(isOne: false), Cloud(isOne: false));
        for (var at = 0; at < 8; at++) server.Put($"第 {at} 篇\n", $"{at}.md");
        ITransport now = server;
        var line = new Turning(() => now);
        var kit = await Connect(server, over: line);
        now = other;
        await kit.Library.Reconnect(kit.Place, (await kit.Library.Places()).Single().Origin, new Grant(new Grant.Shape("dropbox", "APP", "T1", "R1", Account: "老王")).Secret);
        Assert.Equal(new Origin.Dropbox("/笔记", "老王"), (await kit.Library.Places()).Single().Origin);
        await kit.Refresh();
        Assert.Empty((await kit.Status()).Held);
        Handy.Same(server.All, other.All);
        Assert.Equal(8, (await kit.Library.Docs()).Count);
    }

    private sealed class Turning(Func<ITransport> now) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => now().Send(ask, cancel);
    }

    // 令牌

    /// <summary>别家登录来的令牌一次都不送过去。</summary>
    [GitTheory, CloudsAnd("gitlab", "onedrive", "dropbox", "onedrive-cn")]
    public async Task 别家的令牌不送过去(bool isOne, string service)
    {
        var server = Cloud(isOne);
        if (service == server.ServiceId) return;
        var library = Library(Scratch(), transport: server);
        var secret = new Grant(new Grant.Shape(service, "APP", Hidden, "R1")).Secret;
        var trouble = await Refuses(() => library.Folders(Top(isOne), secret));
        Assert.Equal((TroubleCode.BadCredentials, "换了地方，要重新登录"), (trouble.Code, trouble.Message));
        Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => library.AddRemote("网盘", server.Origin, secret))).Code);
        Assert.Empty(server.Requests);
    }

    /// <summary>挑文件夹的时候换来的新令牌，接着连上用的就是它，也存进了密钥库；磁盘上哪儿都没有。</summary>
    [GitTheory, Clouds]
    public async Task 挑文件夹时换的新令牌留得住(bool isOne)
    {
        var server = Cloud(isOne);
        server.Token = Hidden + "2";
        var renewed = 0;
        server.Clerk = form =>
        {
            renewed++;
            // 微软要说清楚续哪些，Dropbox 不写。
            Assert.Equal(isOne, form.Contains("scope=Files.ReadWrite%20offline_access"));
            return new HttpReply(200, HttpAsk.Table(), $$"""{"access_token":"{{Hidden}}2","refresh_token":"{{Hidden}}3","expires_in":3600}""".Bytes());
        };
        var (home, secrets) = (Scratch(), new Secrets());
        var library = Library(home, secrets, server);
        var secret = new Grant(new Grant.Shape(server.ServiceId, "APP", Hidden, Hidden + "R", Account: "小陈")).Secret;
        var folder = (await library.Folders(Top(isOne), secret)).Single(folder => folder.Name == "笔记");
        var place = (await library.AddRemote("网盘", folder.Origin, secret)).Id;
        await library.Refresh(place);
        Assert.Equal(1, renewed);
        var saved = Grant.Of(secrets.All.Values.Single())!.Inside;
        // 新的回应里没再说是谁，还记得是谁。
        Assert.Equal((Hidden + "2", Hidden + "3", "小陈"), (saved.Access, saved.Refresh, saved.Account));
        await library.Stop();
        foreach (var file in Directory.GetFiles(home.Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            Assert.Equal(-1, File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.UTF8.GetBytes(Hidden)));
        }
    }

    /// <summary>世纪互联的走它自己的门：地址、令牌都不混用。</summary>
    [Fact]
    public async Task 世纪互联的走另一个门()
    {
        var seen = new List<HttpAsk>();
        var line = new Meddler(new Script(ask => ask.Url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal)
            ? new HttpReply(200, HttpAsk.Table(), "{\"access_token\":\"新的\",\"refresh_token\":\"R2\",\"expires_in\":3600}".Bytes())
            : ask.Header("Authorization") != "Bearer 新的" ? new HttpReply(401)
            : new HttpReply(200, HttpAsk.Table(), "{\"value\":[{\"id\":\"F\",\"name\":\"笔记\",\"folder\":{}}]}".Bytes())), before: seen.Add);
        var library = Library(Scratch(), transport: line);
        var china = new Origin.OneDrive(IsChina: true);
        var found = Assert.Single(await library.Folders(china, new Grant(new Grant.Shape(Services.China.Id, "APP", "旧的", "R1")).Secret));
        Assert.Equal(new Origin.OneDrive("F", "笔记", IsChina: true), found.Origin);
        Assert.Equal(["microsoftgraph.chinacloudapi.cn", "login.chinacloudapi.cn", "microsoftgraph.chinacloudapi.cn"], seen.Select(ask => ask.Url.Host));
        Assert.Contains("scope=https%3A%2F%2Fmicrosoftgraph.chinacloudapi.cn%2FFiles.ReadWrite%20offline_access", seen[1].Body!.Text());
        seen.Clear();
        // 全球版的令牌不送到中国版，反过来也一样。
        foreach (var (origin, service) in ((Origin, string)[])[(china, "onedrive"), (new Origin.OneDrive(), Services.China.Id)])
        {
            Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => library.Folders(origin, new Grant(new Grant.Shape(service, "APP", "旧的", "R1")).Secret))).Code);
        }
        Assert.Empty(seen);
    }

    /// <summary>单位的盘不让写 SharePoint 了：只有这一处停下来，说清楚要做什么；另一处照常，哪儿都看不见令牌。</summary>
    [GitFact]
    public async Task 不让写了只有这一处停下来()
    {
        var (office, box) = (Own(new FakeCloud(isOne: true, isWork: true, more: $"host={FakeCloud.Host}")), Cloud(isOne: false));
        office.Put("春茶\n", "单位.md");
        box.Put("春茶\n", "自己.md");
        var isBarred = false;
        var secrets = new Secrets();
        var library = Library(Scratch(), secrets, new Meddler(new Both(office, box), (ask, reply) => isBarred ? OfficeTests.Barred(ask, reply) : reply));
        // 那台主机忽然不认手上的那一张了。
        office.Plan = ask => isBarred && ask.Url.Host == FakeCloud.Host ? new Fault.Status(401) : null;
        var (stuck, fine) = ((await library.AddRemote("单位", office.Origin, office.Secret)).Id, (await library.AddRemote("自己的", box.Origin, box.Secret)).Id);
        foreach (var place in (PlaceId[])[stuck, fine]) await library.Refresh(place);
        // 换来的那一张和新的续期令牌都存进了密钥库。
        Assert.Contains(secrets.All.Values, secret => Grant.Of(secret)!.Inside is { Site.Host: FakeCloud.Host, Refresh: not "R1" });
        isBarred = true;
        var home = Scratch();
        foreach (var path in (string[])["单位.md", "自己.md"]) await new Desk(library, stuck, home, home).Edit(path, "春茶一两\n");
        var trouble = await Refuses(() => library.Refresh(stuck));
        await library.Refresh(fine);
        Assert.Equal((TroubleCode.BadCredentials, "这个单位账号要先允许 Markio 写 SharePoint"), (trouble.Code, trouble.Message));
        var status = await library.Status(stuck);
        Assert.Equal((trouble.Message, true, null), (status.Trouble, status.NeedsYou(), (await library.Status(fine)).Trouble));
        Assert.Equal(("春茶\n", "春茶一两\n"), (office.All["单位.md"], box.All["自己.md"]));
        Assert.DoesNotContain("Bearer", $"{trouble}");
        Assert.Empty(office.Wrong);
        // 同意了，点一下就接着传，字都在。
        isBarred = false;
        await library.Refresh(stuck);
        Assert.Equal(("春茶一两\n", null), (office.All["单位.md"], (await library.Status(stuck)).Trouble));
    }

    /// <summary>照主机分给两处。</summary>
    private sealed class Both(FakeCloud one, FakeCloud box) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => (ask.Url.Host.EndsWith("dropboxapi.com", StringComparison.Ordinal) ? box : one).Send(ask, cancel);
    }

    private sealed class Script(Func<HttpAsk, HttpReply> answer) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => Task.FromResult(answer(ask));
    }

    /// <summary>对面把下一页、续传的地址指到别处、指到不加密的地方：不跟过去，令牌一次都不带。</summary>
    [Theory, InlineData("https://evil.example/v1.0/me/drive/root/delta?token=2"), InlineData("http://graph.microsoft.com/v1.0/me/drive/root/delta?token=2")]
    public async Task 下一页指到别处的不跟(string next)
    {
        var seen = new List<string>();
        var line = new Script(ask =>
        {
            seen.Add(ask.Url.OriginalString);
            return new HttpReply(200, HttpAsk.Table(), $"{{\"value\":[],\"@odata.nextLink\":\"{next}\"}}".Bytes());
        });
        var remote = new Origin.OneDrive("F").Remote(new Grant(new Grant.Shape("onedrive", "APP", "T1")).Secret, line)!;
        Assert.Contains("没有跟过去", (await Assert.ThrowsAsync<Trouble>(() => remote.List(default))).Message);
        Assert.Equal(["https://graph.microsoft.com/v1.0/me/drive/root/delta"], seen);
    }

    // 只看不改

    [GitTheory, Clouds]
    public async Task 只看不改的什么都不往里写(bool isOne)
    {
        var server = Cloud(isOne);
        server.Put("春茶\n", "一.md");
        var kit = await Connect(server);
        await kit.Library.SetReadOnly(kit.Place, true);
        server.Put("秋茶\n", "一.md");
        if (!isOne) server.Put("挪到一半\n", ".markio-case-二.md");
        server.ForgetRequests();
        for (var turn = 0; turn < 3; turn++) await kit.Refresh();
        Assert.Equal("秋茶\n", (await kit.Library.Open(await kit.Desk.Id("一.md"))).Text);
        Assert.Equal(0, kit.Count(ask => FakeCloud.IsWrite(ask) || FakeCloud.IsMove(ask) || FakeCloud.IsRemoval(ask) || ask.Url.AbsolutePath.EndsWith("/children", StringComparison.Ordinal) && ask.Method == "POST"));
        Assert.Equal(isOne ? 0 : 1, server.Leftovers.Count);
    }

    // 歇一会儿

    /// <summary>说太快了：状态里说得出过几秒再试，不算连不上，不叫人来管；到点自己接着传。</summary>
    [GitTheory, Clouds]
    public async Task 说太快了到点自己再试(bool isOne)
    {
        var server = Cloud(isOne);
        server.Put("春茶\n", "一.md");
        var kit = await Connect(server, Still with { Settle = TimeSpan.Zero });
        kit.Library.Start();
        await Handy.Until(async () => await kit.Status() is { LastSynced: not null, IsSyncing: false });
        var said = 0L;
        server.Plan = ask =>
        {
            if (!FakeCloud.IsWrite(ask) || said > 0) return null;
            said = Stopwatch.GetTimestamp();
            return new Fault.Slow(2);
        };
        await kit.Desk.Edit("一.md", "春茶一两\n");
        await Handy.Until(async () => (await kit.Status()).Kind == TroubleCode.Busy);
        var status = await kit.Status();
        Assert.Contains("过 2 秒再试", status.Trouble);
        Assert.InRange(status.Seconds()!.Value, 1, 2);
        Assert.Equal("过 2 秒再试", status.Why(status.Until!.Value.AddSeconds(-1.5)));
        Assert.False(status.NeedsYou());
        // 歇着的时候人又写、又点同步，都不去敲门。
        await Handy.Until(async () => !(await kit.Status()).IsSyncing);
        server.ForgetRequests();
        await kit.Desk.Edit("一.md", "春茶二两\n");
        Assert.Equal(TroubleCode.Busy, (await Refuses(kit.Refresh)).Code);
        Assert.DoesNotContain(server.Requests, ask => ask.Url.Host != "notify.dropboxapi.com");
        await Handy.Until(() => Task.FromResult(server.All["一.md"] == "春茶二两\n"));
        Assert.True(Stopwatch.GetElapsedTime(said) >= TimeSpan.FromSeconds(2));
        await Handy.Until(async () => await kit.Status() is { Trouble: null, Until: null, Kind: null, IsSyncing: false });
        Assert.Null((await kit.Status()).Why());
    }

    // 挂着等

    private static bool IsWaiting(HttpAsk ask) => ask.Url.Host == "notify.dropboxapi.com";

    /// <summary>窗口在前面的时候挂着等，一说变了马上取，不用等下一次去看；退到后面就不等了，回来接着等。</summary>
    [GitFact]
    public async Task 挂着等变了马上取退到后面不等()
    {
        var server = Cloud(isOne: false);
        server.Put("春茶\n", "一.md");
        var kit = await Connect(server, Still with { Settle = TimeSpan.FromMilliseconds(50), Doze = TimeSpan.Zero });
        kit.Library.Start();
        await Handy.Until(() => Task.FromResult(kit.Count(IsWaiting) > 0));
        await Handy.Until(async () => await kit.Status() is { LastSynced: not null, IsSyncing: false });

        async Task Stir(string text)
        {
            await Task.Yield();
            server.Put(text, "一.md");
        }

        await Stir("夏茶\n");
        await Handy.Until(async () => (await kit.Library.Open(await kit.Desk.Id("一.md"))).Text == "夏茶\n", "变了没有马上取");
        // 说完接着等，没有转个不停；带的是新的标记，不带令牌。
        await Task.Delay(1_500);
        var asks = server.Requests.Where(IsWaiting).ToList();
        Assert.InRange(asks.Count, 2, 4);
        Assert.All(asks, ask => Assert.Null(ask.Header("Authorization")));
        Assert.True(asks[^1].Patience > TimeSpan.FromSeconds(150));
        Assert.NotEqual(asks[0].Body!.Text(), asks[^1].Body!.Text());

        kit.Library.Front(false);
        await Task.Delay(200);
        server.ForgetRequests();
        await Stir("秋茶\n");
        await Task.Delay(700);
        Assert.Empty(server.Requests);
        kit.Library.Front(true);
        kit.Library.Wake();
        await Handy.Until(() => Task.FromResult(kit.Count(IsWaiting) >= 1));
        await Handy.Until(async () => (await kit.Library.Open(await kit.Desk.Id("一.md"))).Text == "秋茶\n");
        await kit.Library.Stop();
        server.ForgetRequests();
        await Task.Delay(300);
        Assert.Empty(server.Requests);
    }

    /// <summary>挂着等不成的（断网、让歇一会儿）隔一阵再挂，不转个不停；定时去看的照旧。</summary>
    [GitTheory, InlineData(0), InlineData(1), InlineData(2)]
    public async Task 挂不住的隔一阵再挂(int how)
    {
        var server = Cloud(isOne: false);
        server.Put("春茶\n", "一.md");
        server.Plan = ask => !IsWaiting(ask) ? null : how switch { 0 => new Fault.Lost(), 1 => new Fault.Slow(30), _ => new Fault.Status(500) };
        var kit = await Connect(server, Still with { Sync = TimeSpan.FromMilliseconds(300) });
        kit.Library.Start();
        await Task.Delay(2_000);
        Assert.InRange(kit.Count(IsWaiting), 1, 3);
        // 等的那一条让歇的，整处都跟着歇。
        server.Put("夏茶\n", "一.md");
        if (how == 1) Assert.Equal(TroubleCode.Busy, (await Refuses(kit.Refresh)).Code);
        else await Handy.Until(async () => (await kit.Library.Open(await kit.Desk.Id("一.md"))).Text == "夏茶\n");
    }

    /// <summary>窗口都看不见的时候网换了一下：马上去看一眼，可是不接着挂；看得见了才挂。</summary>
    [GitFact]
    public async Task 在后面的时候网换了只看一眼不接着挂()
    {
        var server = Cloud(isOne: false);
        server.Put("春茶\n", "一.md");
        var kit = await Connect(server, Still with { Settle = TimeSpan.FromMilliseconds(50), Doze = TimeSpan.Zero });
        kit.Library.Start();
        await Handy.Until(() => Task.FromResult(kit.Count(IsWaiting) > 0));
        await Handy.Until(async () => await kit.Status() is { LastSynced: not null, IsSyncing: false });
        kit.Library.Front(false);
        await Task.Delay(200);
        server.ForgetRequests();
        kit.Library.Wake();
        await Handy.Until(() => Task.FromResult(kit.Count(server.IsList) > 0));
        await Task.Delay(700);
        Assert.Equal(0, kit.Count(IsWaiting));
        kit.Library.Front(true);
        await Handy.Until(() => Task.FromResult(kit.Count(IsWaiting) > 0));
    }

    /// <summary>断了好一阵，挂不住的越隔越久；网一通、叫醒了，马上接着挂。它自己说过歇几秒再挂的，照它说的等。</summary>
    [GitTheory, InlineData(false), InlineData(true)]
    public async Task 叫醒了马上接着挂(bool isTold)
    {
        var server = Cloud(isOne: false);
        server.Put("春茶\n", "一.md");
        var line = new Meddler(server, (ask, reply) => reply, ask => { });
        ITransport told = new Backing(server, () => isTold);
        var kit = await Connect(server, Still with { Sync = TimeSpan.FromSeconds(4), Settle = TimeSpan.FromMilliseconds(250), Doze = TimeSpan.Zero }, isTold ? told : line);
        server.Plan = ask => IsWaiting(ask) && !isTold ? new Fault.Lost() : null;
        kit.Library.Start();
        await Handy.Until(() => Task.FromResult(kit.Count(IsWaiting) > 0));
        if (!isTold) await Task.Delay(3_800);
        server.Plan = null;
        server.ForgetRequests();
        var clock = Stopwatch.StartNew();
        kit.Library.Wake();
        if (isTold)
        {
            await Task.Delay(1_500);
            Assert.Equal(0, kit.Count(IsWaiting));
        }
        await Handy.Until(() => Task.FromResult(kit.Count(IsWaiting) > 0));
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, isTold ? 4 : 1.2);
    }

    /// <summary>挂着的那一条马上回来，说没变，歇三秒再挂。</summary>
    private sealed class Backing(FakeCloud server, Func<bool> isOn) : ITransport
    {
        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            if (!IsWaiting(ask) || !isOn()) return await server.Send(ask, cancel);
            // 记一笔，不真的挂上去。
            await Record.ExceptionAsync(() => server.Send(ask, new CancellationToken(canceled: true)));
            return new HttpReply(200, HttpAsk.Table(), "{\"changes\":false,\"backoff\":3}".Bytes());
        }
    }

    /// <summary>说变了，可是取目录要等很久才失败：也算没成，越隔越久，不一趟接一趟地来。</summary>
    [GitFact]
    public async Task 等很久才失败的也越隔越久()
    {
        var server = Cloud(isOne: false);
        server.Put("春茶\n", "一.md");
        var isBad = false;
        var kit = await Connect(server, Still with { Settle = TimeSpan.FromMilliseconds(50), Steady = TimeSpan.FromMilliseconds(100) }, new Late(server, () => isBad));
        isBad = true;
        server.ForgetRequests();
        kit.Library.Start();
        await Task.Delay(5_000);
        Assert.InRange(kit.Count(server.IsList), 2, 6);
    }

    /// <summary>挂着的马上说变了；取目录的等一会儿才说等不到。</summary>
    private sealed class Late(FakeCloud server, Func<bool> isBad) : ITransport
    {
        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            if (!isBad() || !IsWaiting(ask) && !server.IsList(ask)) return await server.Send(ask, cancel);
            if (IsWaiting(ask)) return new HttpReply(200, HttpAsk.Table(), "{\"changes\":true}".Bytes());
            await Task.Delay(300, cancel);
            await Record.ExceptionAsync(() => server.Send(ask, new CancellationToken(canceled: true)));
            throw Fault.Late();
        }
    }

    // 换成别的一种来源

    /// <summary>换到另一种来源去，没给新的密码：登录来的、自己填的，都不跟过去。一个请求都不发，原来那处照常。</summary>
    [GitTheory, Clouds]
    public async Task 换成别的来源登录的不跟过去(bool isOne)
    {
        var server = Cloud(isOne);
        server.Put("春茶\n", "一.md");
        var asked = new List<HttpAsk>();
        var kit = await Connect(server, over: new Meddler(server, before: asked.Add));
        asked.Clear();
        foreach (var origin in (Origin[])[new Origin.WebDav("https://nas.example/dav/", "chen"), new Origin.S3("https://s3.example", "cn-north-1", "bi-ji", "", "AK"), new Origin.Git("https://git.example/chen/notes.git"), isOne ? new Origin.Dropbox() : new Origin.OneDrive()])
        {
            var trouble = await Refuses(() => kit.Library.Reconnect(kit.Place, origin, null));
            Assert.Equal((TroubleCode.BadCredentials, "换了地方，要重新登录"), (trouble.Code, trouble.Message));
        }
        Origin other = isOne ? new Origin.Dropbox() : new Origin.OneDrive();
        Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => kit.Library.Folders(other, kit.Place))).Code);
        // 登录来的那一整份当成密码填进来，也不送出去。
        Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => kit.Library.AddRemote("家里", new Origin.WebDav("https://nas.example/dav/", "chen"), server.Secret))).Code);
        Assert.Empty(asked);
        server.Put("夏茶\n", "一.md");
        await kit.Refresh();
        Assert.Equal("夏茶\n", (await kit.Library.Open(await kit.Desk.Id("一.md"))).Text);
    }

    [Fact]
    public async Task 换成别的来源自己填的不跟过去()
    {
        var server = new FakeDav();
        server.Put("春茶\n", "一.md");
        var asked = new List<HttpAsk>();
        var library = Library(Scratch(), transport: new Meddler(server, before: asked.Add));
        var place = (await library.AddRemote("家里", new Origin.WebDav(FakeDav.Address, "小陈"), "密码")).Id;
        asked.Clear();
        foreach (var isOne in (bool[])[true, false])
        {
            Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => library.Folders(Top(isOne), place))).Code);
            Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => library.MakeFolder("新的", Top(isOne), place))).Code);
            Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => library.Reconnect(place, Top(isOne), null))).Code);
        }
        Assert.Equal(TroubleCode.BadCredentials, (await Refuses(() => library.Reconnect(place, new Origin.Git("https://git.example/chen/notes.git", User: "chen"), null))).Code);
        Assert.Empty(asked);
        await library.Refresh(place);
        Assert.Single(await library.Docs());
    }
}
