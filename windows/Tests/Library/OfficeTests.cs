using System.Text.RegularExpressions;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>单位的盘：上传、下载要另外带那台 SharePoint 的令牌。一来一回怎么写在 <c>sharepoint.json</c>，这里试几个请求一起来的，和引擎接上假的对面。</summary>
public partial class OfficeTests : CloudBench
{
    private const long At = 1_800_000_000;
    private const string Host = FakeCloud.Host, Other = "zhou-my.sharepoint.com";

    /// <summary>换令牌的地方：每次都给新的，用过的续期令牌当场作废。</summary>
    private sealed class Clerk(Func<int, Task>? before = null) : ITransport
    {
        private string good = "R1";

        /// <summary>要的都是哪一种。</summary>
        public List<string> Asked { get; } = [];

        public Func<string, HttpReply?> Refuse { get; set; } = _ => null;

        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            var form = ask.Body!.Text().Split('&').Select(part => part.Split('=')).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
            int turn;
            lock (Asked)
            {
                Assert.Equal(good, form["refresh_token"]);
                Asked.Add(form["scope"]);
                turn = Asked.Count;
                if (Refuse(form["scope"]) is { } no) return no;
                good = $"R{turn + 1}";
            }
            if (before is not null) await before(turn);
            return new HttpReply(200, HttpAsk.Table(), $"{{\"access_token\":\"{(form["scope"].Contains("sharepoint") ? "S" : "T")}{turn + 1}\",\"refresh_token\":\"R{turn + 1}\",\"expires_in\":3600}}".Bytes());
        }
    }

    private static Key Make(Clerk clerk, long left = 3_600, List<string>? stored = null) =>
        new(new Grant(new Grant.Shape("onedrive", "APP", "T1", "R1", At + left)).Secret, new SignIn(clerk) { Now = () => DateTimeOffset.FromUnixTimeSeconds(At) })
        {
            Store = secret =>
            {
                Thread.Sleep(20);
                lock (stored ??= []) stored.Add(secret);
            },
        };

    [GeneratedRegex(@"\b[TSR]\d+\b")]
    private static partial Regex Secrets();

    /// <summary>几片一起被退回来：只换一次，存好了才给，都拿到同一张。</summary>
    [Fact]
    public async Task 几个一起要只换一次先存好()
    {
        var (gate, stored) = (new TaskCompletionSource(), new List<string>());
        var clerk = new Clerk(_ => gate.Task);
        var key = Make(clerk, stored: stored);
        var all = Enumerable.Range(0, 12).Select(_ => Task.Run(async () => (await key.For(Host, null, default), stored.Count))).ToList();
        await Task.Delay(30);
        gate.SetResult();
        Assert.All(await Task.WhenAll(all), one => Assert.Equal(("S2", 1), one));
        Assert.Equal([$"https://{Host}/.default offline_access"], clerk.Asked);
        var kept = Markio.Grant.Of(stored.Single())!.Inside;
        Assert.Equal(("T1", "R2", new Grant.Site(Host, "S2", At + 3_600)), (kept.Access, kept.Refresh, kept.Site));
        // 被退回来的是换之前的那一张，不用再换。
        Assert.Equal("S2", await key.For(Host, "S1", default));
        Assert.Equal((Host, 1), (key.Host, clerk.Asked.Count));
        // 接口的那一张没有动，也没有混。
        Assert.Equal("T1", await key.Ready(default));
    }

    /// <summary>接口的、那一台的同时要换：都要用掉续期令牌，一个接一个，后一个用前一个换来的。谁也拿不到另一张。</summary>
    [Theory, InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public async Task 两张一起换一个接一个(int seed)
    {
        var dice = new Random(seed);
        var clerk = new Clerk(_ => Task.Delay(dice.Next(1, 12)));
        var key = Make(clerk, left: 100);
        var all = Enumerable.Range(0, 16).Select(at => Task.Run(async () =>
        {
            await Task.Delay(at % 5);
            return at % 2 == 0 ? await key.Ready(default) : await key.For(Host, null, default);
        })).ToList();
        var got = await Task.WhenAll(all);
        for (var at = 0; at < got.Length; at++) Assert.StartsWith(at % 2 == 0 ? "T" : "S", got[at]);
        Assert.Equal(2, clerk.Asked.Count);
        var inside = Markio.Grant.Of(key.Secret)!.Inside;
        Assert.Equal(("R3", Host), (inside.Refresh, inside.Site?.Host));
    }

    /// <summary>那一台的换不来，接口的照用：要列目录的不受牵连，也不多换。</summary>
    [Fact]
    public async Task 那一台的换不来不连累接口的()
    {
        var clerk = new Clerk { Refuse = scope => scope.Contains("sharepoint") ? new HttpReply(400, HttpAsk.Table(), "{\"error\":\"invalid_grant\",\"suberror\":\"consent_required\"}".Bytes()) : null };
        var key = Make(clerk, left: 100);
        var bad = Record.ExceptionAsync(() => key.For(Host, null, default));
        Assert.Equal("T3", await key.Ready(default));
        var trouble = Assert.IsType<Trouble>(await bad);
        Assert.Equal((TroubleCode.BadCredentials, "这个单位账号要先允许 Markio 写 SharePoint"), (trouble.Code, trouble.Message));
        Assert.Null(key.Host);
        // 换了一台主机的，是另外一张。
        clerk.Refuse = _ => null;
        Assert.Equal(("S4", "S5"), (await key.For(Host, null, default), await key.For(Other, null, default)));
        Assert.Equal(Other, key.Host);
    }

    /// <summary>印出来的都看不见里面。</summary>
    [Fact]
    public void 印出来看不见()
    {
        var shape = new Grant.Shape("onedrive", "APP", "T1", "R1", Site: new Grant.Site(Host, "S1"));
        Assert.DoesNotMatch(Secrets(), $"{shape} {shape.Site} {new Grant(shape)} {new Key(new Grant(shape).Secret, new SignIn(new Clerk()))}");
        // 以前存的没有这一样，照样读得出来；存进去再读出来还在。
        Assert.Null(Markio.Grant.Of("{\"service\":\"onedrive\",\"app\":\"APP\",\"access\":\"T1\"}")!.Inside.Site);
        Assert.Equal(shape, Markio.Grant.Of(new Grant(shape).Secret)!.Inside);
    }

    // 接上假的对面

    private FakeCloud Office(string more = "&content=host") => Own(new FakeCloud(isOne: true, isWork: true, more: $"host={Host}{more}"));

    /// <summary>传、换、一片一片传、取，都要带那一台的令牌：两台设备照样一个字不差，哪一张都没有送错地方。</summary>
    [GitTheory, InlineData("&content=host"), InlineData("&content=graph"), InlineData("&content=direct"), InlineData("")]
    public async Task 上传下载都要令牌照样同步(string more)
    {
        var server = Office(more);
        var (one, two) = (Device(server), Device(server, "手机"));
        for (var at = 0; at < 5; at++) one.Put($"{at}.md", Handy.Lines(at * 10, at * 10 + 6));
        var sound = Noise(2 * OneDrive.Slice + 1_000);
        one.Disk.Put(sound, "录音.m4a");
        await Fine(one);
        await Fine(two);
        Same(server, one, two);
        // 逐字节比，不当成文字比。
        foreach (var data in (byte[][])[server.Files["录音.m4a"], File.ReadAllBytes(one.Disk.File("录音.m4a")), File.ReadAllBytes(two.Disk.File("录音.m4a"))])
        {
            Assert.True(sound.AsSpan().SequenceEqual(data), $"该有 {sound.Length} 个字节，是 {data.Length} 个");
        }
        two.Put("0.md", "改过了\n");
        await Fine(two);
        await Fine(one);
        Same(server, one, two);
        Assert.Equal(("改过了\n", 6), (one.Disk.Text("0.md"), server.All.Count));
    }

    /// <summary>一直开着的：头一次问一下、换一次，以后直接带；用过的续期令牌当场作废也接得上。</summary>
    [GitFact]
    public async Task 换一次以后直接带()
    {
        var server = Office("&content=host&rotate=1");
        var one = Device(server);
        for (var at = 0; at < 4; at++) server.Put($"第 {at} 篇\n", $"{at}.md");
        using var ledger = one.Ledger();
        var secret = server.Secret;
        var key = new Key(secret, new SignIn(server)) { Store = fresh => secret = fresh };
        var engine = new Engine(one.Folder, server.Origin.Remote(secret, server, key)!, ledger, "书房") { Now = one.Clock.Now };
        Fine(await engine.Run());
        int Swaps() => Count(server, ask => ask.Url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal));
        int Homes() => Count(server, ask => ask.Url.Query == "?$select=webUrl");
        Assert.Equal((1, 1), (Swaps(), Homes()));
        server.ForgetRequests();
        for (var at = 0; at < 4; at++) one.Put($"{at}.md", $"改过 {at}\n");
        Fine(await engine.Run());
        Assert.Equal((0, 0), (Swaps(), Homes()));
        Assert.All(server.Requests.Where(ask => ask.Url.Host == Host), ask => Assert.StartsWith("Bearer S", ask.Header("Authorization")));
        // 关掉重开，存着的那一张接着用。
        server.ForgetRequests();
        one.Put("0.md", "又改了\n");
        var again = new Engine(one.Folder, server.Origin.Remote(secret, server)!, ledger, "书房") { Now = one.Clock.Now };
        Fine(await again.Run());
        Assert.Equal(0, Swaps());
        Same(server, one);
    }

    /// <summary>不给那一台的令牌，管理员没同意就是这么回的。</summary>
    internal static HttpReply Barred(HttpAsk ask, HttpReply reply) => !ask.Url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal) ? reply
        : new HttpReply(400, HttpAsk.Table(), "{\"error\":\"invalid_grant\",\"suberror\":\"consent_required\",\"error_description\":\"AADSTS65001 R1\"}".Bytes());

    /// <summary>管理员不同意了：说清楚，马上停，只说这一句；两边都没动坏，同意了接着传。</summary>
    [GitFact]
    public async Task 没同意的说清楚两边都不动()
    {
        var server = Office("");
        var one = Device(server);
        server.Put(Handy.Lines(0, 6), "0.md");
        await Fine(one);
        one.Put("0.md", "改过了\n");
        for (var turn = 0; turn < 2; turn++)
        {
            server.ForgetRequests();
            var report = await one.Sync(over: new Meddler(server, Barred));
            Assert.Equal((TroubleCode.BadCredentials, "这个单位账号要先允许 Markio 写 SharePoint"), (report.Stopped?.Code, report.Stopped?.Message));
            Assert.All(report.Troubles.Values, why => Assert.DoesNotMatch(Secrets(), why));
            Assert.Equal(("改过了\n", Handy.Lines(0, 6)), (one.Disk.Text("0.md"), server.All["0.md"]));
            Assert.Equal(1, Count(server, ask => ask.Url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal)));
        }
        await Fine(one);
        Same(server, one);
        Assert.Equal("改过了\n", server.All["0.md"]);
    }

    /// <summary>换来的那一张它也不认（登记时只勾了看，没勾写）：头一篇算没成，第二篇还是不认就整处停下说清楚。不能一篇换一次令牌。</summary>
    [GitFact]
    public async Task 换来的也不认只换一次()
    {
        var server = Office("");
        var one = Device(server);
        for (var at = 0; at < 5; at++) server.Put($"第 {at} 篇\n", $"{at}.md");
        await Fine(one);
        for (var at = 0; at < 5; at++) one.Put($"{at}.md", $"改过 {at}\n");
        server.ForgetRequests();
        server.Plan = ask => ask.Header("Authorization")?.StartsWith("Bearer S", StringComparison.Ordinal) == true ? new Fault.Status(401) : null;
        var report = await one.Sync();
        Assert.Equal((TroubleCode.BadCredentials, "这个单位账号要先允许 Markio 写 SharePoint"), (report.Stopped?.Code, report.Stopped?.Message));
        Assert.Equal(1, Count(server, ask => ask.Url.AbsolutePath.EndsWith("/token", StringComparison.Ordinal)));
        for (var at = 0; at < 5; at++) Assert.Equal($"改过 {at}\n", one.Disk.Text($"{at}.md"));
        // 权限补上了，接着传。
        server.Plan = null;
        await Fine(one);
        Same(server, one);
        Assert.Equal("改过 4\n", server.All["4.md"]);
    }

    /// <summary>续期令牌已经作废了（改过密码、别处用掉了）：重新登录就好，不能叫人去找管理员。</summary>
    [GitFact]
    public async Task 续期令牌作废了叫人重新登录()
    {
        var server = Office("&rotate=1");
        var key = new Key(new Grant(new Grant.Shape("onedrive", "APP", "T1", "R9")).Secret, new SignIn(server));
        var trouble = await Assert.ThrowsAsync<Trouble>(() => server.Origin.Remote(key.Secret, server, key)!.Probe(isWriting: true, default));
        Assert.Equal((TroubleCode.BadCredentials, "要重新登录（invalid_grant）"), (trouble.Code, trouble.Message));
    }

    /// <summary>续期令牌送到了接口那一台：假的那边把两台接在同一个门上，这里要自己看得出来。</summary>
    [GitFact]
    public async Task 续期令牌送错了地方看得出来()
    {
        var (server, plain) = (Office(), Own(new FakeCloud(isOne: true)));
        foreach (var (cloud, host) in ((FakeCloud, string)[])[(server, "graph.microsoft.com"), (server, Host), (plain, "graph.microsoft.com"), (plain, "up.example")])
        {
            var before = cloud.Wrong.Count;
            var reply = await cloud.Send(new HttpAsk("POST", new Uri($"https://{host}/common/oauth2/v2.0/token"), HttpAsk.Table(("Content-Type", "application/x-www-form-urlencoded")),
                "client_id=APP&grant_type=refresh_token&refresh_token=R1".Bytes()), default);
            Assert.Equal((404, before + 1), (reply.Status, cloud.Wrong.Count));
        }
    }

    /// <summary>连的时候就试得出来，那时就说清楚，不等写到一半。试的东西也收走了。</summary>
    [GitFact]
    public async Task 没同意的连的时候就说()
    {
        var server = Office("&refuse=1");
        var trouble = await Assert.ThrowsAsync<Trouble>(() => server.Over(server).Probe(isWriting: true, default));
        Assert.Equal((TroubleCode.BadCredentials, "这个单位账号要先允许 Markio 写 SharePoint"), (trouble.Code, trouble.Message));
        Assert.Empty(server.Leftovers);
        Assert.Empty(server.Wrong);
    }

    /// <summary>换令牌的那一步也会断、出错、回登录页：这一趟不算，下一趟接着来，字都在。</summary>
    [GitFact]
    public async Task 换的那一步出事下一趟再来()
    {
        foreach (var fault in (Fault[])[new Fault.Lost(), new Fault.ReplyLost(), new Fault.Login(), new Fault.Status(500), new Fault.Status(401)])
        {
            foreach (var which in (string[])["/token", "?$select=webUrl", "/up/"])
            {
                var server = Office();
                var one = Device(server);
                server.Put("第一篇\n", "0.md");
                await Fine(one);
                one.Put("0.md", "改过了\n");
                var first = Once();
                server.Plan = ask => ask.Url.OriginalString.Contains(which) && first() ? fault : null;
                await one.TrySync();
                server.Plan = null;
                Assert.Equal("改过了\n", one.Disk.Text("0.md"));
                for (var turn = 0; turn < 2; turn++) await Fine(one);
                Same(server, one);
                Assert.Equal("改过了\n", server.All["0.md"]);
            }
        }
    }
}
