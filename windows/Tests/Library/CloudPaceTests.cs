using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>问得多不多、记得多不多、歇得对不对：引擎对着假的两家网盘。</summary>
public class CloudPaceTests : CloudBench
{
    // 歇多久

    /// <summary>没说歇多久的，一次比一次久；中间列目录、开会话都成了也不算好了。隔了一阵没再说，才从头算。</summary>
    [GitTheory, Clouds]
    public async Task 没说歇多久的越歇越久(bool isOne)
    {
        var server = Cloud(isOne);
        var one = Device(server);
        await Fine(one);
        one.Put("新.md", "新的\n");
        long now = 1;
        using var ledger = one.Ledger();
        var engine = new Engine(one.Folder, Paced(server, () => now), ledger, "书房") { Now = one.Clock.Now };
        server.Plan = ask => FakeCloud.IsWrite(ask) ? new Fault.Status(429) : null;
        var waits = new List<double>();
        for (var turn = 0; turn < 8; turn++)
        {
            waits.Add((await engine.Run()).Stopped!.Wait!.Value.TotalSeconds);
            now += (long)((waits[^1] + 0.1) * Stopwatch.Frequency);
        }
        Assert.Equal([5, 10, 20, 40, 80, 160, 300, 300], waits);
        server.Plan = null;
        Fine(await engine.Run());
        now += 360 * Stopwatch.Frequency;
        one.Put("新.md", "又改了\n");
        server.Plan = ask => FakeCloud.IsWrite(ask) || ask.Method == "POST" && ask.Url.AbsolutePath.EndsWith("/createUploadSession", StringComparison.Ordinal) ? new Fault.Status(503) : null;
        Assert.Equal(5, (await engine.Run()).Stopped!.Wait!.Value.TotalSeconds);
    }

    // 目录大的

    private sealed class Script(Func<HttpAsk, JsonObject> answer) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => Task.FromResult(new HttpReply(200, HttpAsk.Table(), answer(ask).ToJsonString().Bytes()));
    }

    private static string Hidden(Origin origin) => new Grant(new Grant.Shape(origin is Origin.OneDrive ? "onedrive" : "dropbox", "APP", "T1")).Secret;

    /// <summary>两万篇的头一次列：花的跟着篇数长，不跟着篇数的平方长。</summary>
    [Fact]
    public async Task 两万篇的目录列得完()
    {
        const int all = 20_000, page = 2_000;
        JsonObject File(int at) => new()
        {
            [".tag"] = "file", ["name"] = $"{at}.md", ["path_lower"] = $"/笔记/第 {at % 40} 夹/{at}.md", ["path_display"] = $"/笔记/第 {at % 40} 夹/{at}.md", ["rev"] = $"{at}", ["size"] = 3,
        };
        var pages = Enumerable.Range(0, all / page).Select(at => new JsonObject
        {
            ["entries"] = new JsonArray([.. Enumerable.Range(at * page, page).Select(File)]), ["cursor"] = $"{at + 1}", ["has_more"] = at + 1 < all / page,
        }.ToJsonString().Bytes()).ToList();
        var origin = new Origin.Dropbox("/笔记");
        var remote = origin.Remote(Hidden(origin), new Meddler(new Nothing(), (ask, _) => new HttpReply(200, HttpAsk.Table(), pages[JsonNode.Parse(ask.Body!)!["cursor"] is { } cursor ? int.Parse(cursor.GetValue<string>()) : 0])))!;
        var before = GC.GetTotalAllocatedBytes(precise: true);
        Assert.Equal(all, (await remote.List(default)).Files.Count);
        var used = (GC.GetTotalAllocatedBytes(precise: true) - before) >> 20;
        Assert.True(used < 1_000, $"用了 {used} MB");
    }

    private sealed class Nothing : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => Task.FromResult(new HttpReply(200));
    }

    /// <summary>同一个位置上文件夹换成了文件，里面的跟着没了；文件夹删了，里面的也没了。</summary>
    [Fact]
    public async Task 文件夹换成了文件里面的跟着没()
    {
        JsonObject One(string tag, string path) => new() { [".tag"] = tag, ["name"] = Paths.Name(path), ["path_lower"] = path, ["path_display"] = path, ["rev"] = path, ["size"] = 3 };
        JsonObject Page(string cursor, params JsonNode[] entries) => new() { ["entries"] = new JsonArray(entries), ["cursor"] = cursor, ["has_more"] = false };
        var turns = new Queue<JsonObject>(
        [
            Page("1", One("file", "/笔记/夹/一.md"), One("file", "/笔记/夹/深/二.md"), One("file", "/笔记/夹子/别的.md"), One("file", "/笔记/另/三.md")),
            Page("2", One("file", "/笔记/夹")),
            Page("3", One("deleted", "/笔记/另")),
        ]);
        var origin = new Origin.Dropbox("/笔记");
        var remote = origin.Remote(Hidden(origin), new Script(_ => turns.Dequeue()))!;
        async Task<string[]> List() => [.. (await remote.List(default)).Files.Select(file => file.Path).Order(StringComparer.Ordinal)];
        Assert.Equal(4, (await List()).Length);
        Assert.Equal(["另/三.md", "夹", "夹子/别的.md"], await List());
        Assert.Equal(["夹", "夹子/别的.md"], await List());
    }

    /// <summary>整个盘里别处的东西看过就扔，连编号都不留着。编号换一种写法，还认得出是同一个。</summary>
    [Fact]
    public async Task 别处的编号不留着()
    {
        JsonObject Item(string id, string up, string name, bool isFolder = false) => new()
        {
            ["id"] = id, ["name"] = name, ["parentReference"] = new JsonObject { ["id"] = up }, [isFolder ? "folder" : "file"] = new JsonObject(), ["eTag"] = id, ["cTag"] = id, ["size"] = 3,
        };
        const string home = "https://graph.microsoft.com/v1.0/me/drive/root/delta";
        var origin = new Origin.OneDrive("ab1!1", "笔记");
        var remote = (OneDrive)origin.Remote(Hidden(origin), new Script(ask =>
        {
            var at = ask.Url.Query is { Length: > 0 } query ? int.Parse(query[(query.LastIndexOf('=') + 1)..]) : 0;
            if (at == 6)
            {
                // 以后再说到的，大小写都换过，还多一个零。
                return new JsonObject { ["value"] = new JsonArray(Item("0AB1!I2", "0AB1!1", "改过名.md")), ["@odata.deltaLink"] = home + "?token=7" };
            }
            var items = new JsonArray();
            if (at == 0) items.Add(new JsonObject { ["id"] = "ab1!root", ["name"] = "root", ["root"] = new JsonObject(), ["folder"] = new JsonObject() });
            if (at == 0) items.Add(Item("ab1!1", "ab1!root", "笔记", isFolder: true));
            if (at == 0) for (var one = 0; one < 3; one++) items.Add(Item($"ab1!i{one}", "ab1!1", $"{one}.md"));
            for (var one = 0; one < 200; one++) items.Add(Item($"ab1!f{at}x{one}", "ab1!root", $"夹{at}-{one}", isFolder: true));
            for (var one = 0; one < 200; one++) items.Add(Item($"ab1!o{at}x{one}", $"ab1!f{at}x{one}", $"{one}.bin"));
            return new JsonObject { ["value"] = items, [at < 5 ? "@odata.nextLink" : "@odata.deltaLink"] = $"{home}?token={at + 1}" };
        }))!;
        Assert.Equal(3, (await remote.List(default)).Files.Count);
        var spelled = (System.Collections.ICollection)typeof(OneDrive).GetField("spelled", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(remote)!;
        Assert.True(spelled.Count <= 8, $"留着 {spelled.Count} 个");
        Assert.Equal(["0.md", "1.md", "改过名.md"], (await remote.List(default)).Files.Select(file => file.Path).Order(StringComparer.Ordinal));
    }

    /// <summary>头一次列大目录，列到一半让歇、断了：歇够了从那一页接着翻，不从头来。没翻完以前什么都不记。</summary>
    [GitTheory, CloudsAnd("slow", "lost")]
    public async Task 列到一半歇够了接着翻(bool isOne, string how)
    {
        var server = Cloud(isOne);
        for (var at = 0; at < 20; at++) server.Put($"第 {at} 篇\n", $"{at}.md");
        var device = Device(server);
        long now = 1;
        using var ledger = device.Ledger();
        var engine = new Engine(device.Folder, Paced(server, () => now), ledger, "书房") { Now = device.Clock.Now };
        HttpAsk? stuck = null;
        var seen = 0;
        // 打开的时候试一次本领，Dropbox 也算在列目录里。
        var first = isOne ? 3 : 4;
        server.Plan = ask =>
        {
            if (!server.IsList(ask) || ++seen != first) return null;
            stuck = ask;
            return how == "slow" ? new Fault.Slow(1) : new Fault.Lost();
        };
        await Assert.ThrowsAsync<Trouble>(() => engine.Run());
        Assert.Empty(ledger.Things());
        Assert.Null(ledger.Fact(Ledger.MarkerFact));
        now += 2 * Stopwatch.Frequency;
        server.ForgetRequests();
        Fine(await engine.Run());
        var next = server.Requests.First(server.IsList);
        Assert.Equal((stuck!.Url.OriginalString, stuck.Body?.Text()), (next.Url.OriginalString, next.Body?.Text()));
        Same(server, device);
        Assert.Equal(20, device.Disk.All().Count);
    }

    /// <summary>接着翻的那一页也作废了：从头来，一篇都不当成没了。</summary>
    [GitTheory, Clouds]
    public async Task 接着翻的那一页作废了从头来(bool isOne)
    {
        var (server, one, _) = await Five(isOne);
        await Fine(one);
        for (var at = 0; at < 20; at++) server.Put($"第 {at} 篇\n", $"多{at}.md");
        long now = 1;
        using var ledger = one.Ledger();
        var marker = ledger.Fact(Ledger.MarkerFact);
        var engine = new Engine(one.Folder, Paced(server, () => now), ledger, "书房") { Now = one.Clock.Now };
        var seen = 0;
        server.Plan = ask => server.IsList(ask) && ++seen == 3 ? new Fault.Slow(1) : null;
        await Assert.ThrowsAsync<Trouble>(() => engine.Run());
        Assert.Equal(marker, ledger.Fact(Ledger.MarkerFact));
        server.Delete("0.md");
        now += 2 * Stopwatch.Frequency;
        var line = 0;
        server.Plan = ask => server.IsList(ask) && line++ == 0 ? new Fault.Status(isOne ? 410 : 400) : null;
        for (var turn = 0; turn < 2; turn++) Fine(await engine.Run());
        Same(server, one);
        Assert.Equal(["0.md"], one.Folder.Trashed().Select(gone => gone.Path));
    }

    // 公司的盘

    /// <summary>公司的盘：取下来的那一台也知道只跟内容的标记，对面只是搬动、标记自己长了，一篇都不重新取。</summary>
    [GitTheory, InlineData(false, 5), InlineData(false, 120), InlineData(true, 5), InlineData(true, 30)]
    public async Task 公司的盘取下来的那台也不重新取(bool isMute, int count)
    {
        var server = Own(new FakeCloud(isOne: true) { IsWork = true, IsMute = isMute });
        var (one, two) = (Device(server), Device(server, "手机"));
        for (var at = 0; at < count; at++) server.Put(Handy.Lines(at * 10, at * 10 + 3), $"夹{at % 3}/{at}.md");
        using var ledger = two.Ledger();
        var engine = new Engine(two.Folder, server.Over(server), ledger, "手机") { Now = two.Clock.Now };
        Fine(await engine.Run());
        await Fine(one);
        void Shift(string mark)
        {
            for (var at = 0; at < count; at++) server.Move($"夹{at % 3}/{(mark == "二" ? "一" : "")}{at}.md", $"夹{at % 3}/{mark}{at}.md");
        }
        Shift("一");
        server.ForgetRequests();
        Fine(await engine.Run());
        // 单独列一夹的时候也不给的，头一回没法不取。
        if (!isMute) Assert.Equal(0, Count(server, FakeCloud.IsRead));
        Shift("二");
        server.ForgetRequests();
        Fine(await engine.Run());
        Assert.Equal(0, Count(server, FakeCloud.IsRead));
        Assert.InRange(server.Requests.Count, 1, count / 5 + (isMute ? count + 6 : 10));
        Same(server, two);
        Assert.Empty(two.Folder.Trashed());
        Assert.Equal(count, server.All.Count);
    }

    /// <summary>多问的那几句问不成，目录照样算列全了：只是标记一长，多取一遍。</summary>
    [GitTheory, InlineData(403), InlineData(500)]
    public async Task 多问的问不成目录照样列(int status)
    {
        var server = Own(new FakeCloud(isOne: true) { IsWork = true });
        for (var at = 0; at < 8; at++) server.Put($"第 {at} 篇\n", at < 6 ? $"夹/{at}.md" : $"{at}.md");
        server.Plan = ask => ask.Method == "GET" && ask.Url.Host == "graph.microsoft.com" && ask.Url.AbsolutePath.Contains("/items/") && !ask.Url.AbsolutePath.EndsWith("/content", StringComparison.Ordinal) && ask.Url.AbsolutePath != $"/v1.0/me/drive/items/{server.Folder}"
            ? new Fault.Status(status) : null;
        var one = Device(server);
        await Fine(one);
        Same(server, one);
    }

    // 没有变化的时候

    /// <summary>只看不改的，没有变化也只问一次。那个文件夹没了照样看得出来，本地的一篇都不动。</summary>
    [GitTheory, Clouds]
    public async Task 只看不改的没有变化也只问一次(bool isOne)
    {
        var (server, one, _) = await Five(isOne);
        using var ledger = one.Ledger();
        var engine = new Engine(one.Folder, server.Over(server), ledger, "书房") { Now = one.Clock.Now, IsWriting = false };
        ledger.Traits = null;
        for (var turn = 0; turn < 2; turn++) Fine(await engine.Run());
        server.ForgetRequests();
        for (var turn = 1; turn <= 2; turn++)
        {
            Fine(await engine.Run());
            Assert.Equal(turn, server.Requests.Count);
            Assert.True(server.IsList(server.Requests[^1]));
        }
        // 没试过写，不能记成会写什么。
        Assert.Null(ledger.Traits);
        server.Delete("");
        Assert.Equal(TroubleCode.NotFound, (await Assert.ThrowsAsync<Trouble>(() => engine.Run())).Code);
        Assert.Equal(5, one.Disk.All().Count);
    }

    // 手上的目录

    /// <summary>两万篇里挪两百篇：每挪一篇只动它自己的，不从头排一遍。</summary>
    [Fact]
    public void 挪一篇不用从头排()
    {
        var atlas = new Atlas("R");
        List<Thing> all = [.. Enumerable.Range(0, 40).Select(at => new Thing($"F{at}", "R", $"夹{at}", Thing.Sort.Folder)), .. Enumerable.Range(0, 20_000).Select(at => new Thing($"I{at}", $"F{at % 40}", $"{at}.md", Thing.Sort.File))];
        atlas.Settle(all, "1");
        var clock = Stopwatch.StartNew();
        for (var at = 0; at < 200; at++) atlas.Put(new Thing($"I{at}", "F1", $"搬过 {at}.md", Thing.Sort.File));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1.5), $"用了 {clock.ElapsedMilliseconds} 毫秒");
        Assert.Equal(("I7", null), (atlas.Find("夹1/搬过 7.md")?.Id, atlas.Find("夹7/7.md")));
    }

    /// <summary>随便挪、随便删、名字只差大小写的也有：每一步都和从头排的一模一样。</summary>
    [Theory, InlineData(1), InlineData(2), InlineData(3)]
    public void 挪来挪去和从头排的一样(int seed)
    {
        var dice = new Random(seed);
        string[] names = ["茶.md", "Tea.md", "tea.md", "TEA.md", "Cafe\u0301.md", "Caf\u00e9.md", "夹", "Folder", "folder"];
        var (atlas, all) = (new Atlas("R"), new Dictionary<string, Thing>());
        for (var turn = 0; turn < 600; turn++)
        {
            var id = $"{dice.Next(14)}";
            if (dice.Next(5) == 0)
            {
                atlas.Drop(id);
                Drop(id);
            }
            else
            {
                List<string> ups = ["R", .. all.Values.Where(thing => thing.IsFolder && thing.Id != id).Select(thing => thing.Id)];
                var kind = all.GetValueOrDefault(id)?.Kind ?? (dice.Next(3) == 0 ? Thing.Sort.Folder : Thing.Sort.File);
                var thing = new Thing(id, ups[dice.Next(ups.Count)], names[dice.Next(names.Length)], kind);
                // 自己套自己的不会有。
                if (IsInside(thing.Up!, id) || all.Values.Any(other => other.Id != id && other.Up == thing.Up && other.Name == thing.Name)) continue;
                atlas.Put(all[id] = thing);
            }
            var fresh = new Atlas("R");
            fresh.Settle(all.Values, "1");
            Assert.Equal(fresh.All.Select(one => (one.Path, one.Thing.Id)).Order(), atlas.All.Select(one => (one.Path, one.Thing.Id)).Order());
            foreach (var (path, thing) in fresh.All)
            {
                Assert.Equal(thing.Id, atlas.Find(path)?.Id);
                Assert.Equal(path, atlas.Near(path)?.Path);
                // 只差大小写的有几个时，认哪一个都行，可是不能说没有。
                Assert.NotNull(atlas.Near(path.ToUpperInvariant()));
                if (thing.IsFolder && fresh.All.Count(one => Paths.Composed(one.Path).Equals(Paths.Composed(path), StringComparison.OrdinalIgnoreCase)) == 1) Assert.Equal(thing.Id, atlas.FolderAt(path.ToLowerInvariant()));
            }
            foreach (var gone in names.Where(name => fresh.Near(name) is null)) Assert.Null(atlas.Near(gone));
        }

        void Drop(string id)
        {
            all.Remove(id);
            foreach (var inner in all.Values.Where(thing => thing.Up == id).Select(thing => thing.Id).ToList()) Drop(inner);
        }

        bool IsInside(string at, string id)
        {
            for (string? up = at; up is not null; up = all.GetValueOrDefault(up)?.Up) if (up == id) return true;
            return false;
        }
    }
}
