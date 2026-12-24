using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>登录、换令牌。登录的服务器是测试里的，回来的那一下是真的走 127.0.0.1。</summary>
public class SignInTests
{
    /// <summary>哪一个字都不许露出来。</summary>
    private const string Hidden = "bumenggaosubieren";

    /// <summary>换令牌的地方。</summary>
    private sealed class Clerk(Func<IReadOnlyDictionary<string, string>, HttpReply> answer) : ITransport
    {
        public List<(string Url, IReadOnlyDictionary<string, string> Form)> Asked { get; } = [];

        public Func<Task> Before { get; init; } = () => Task.CompletedTask;

        public async Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel)
        {
            await Before();
            Assert.Equal(("POST", "application/x-www-form-urlencoded", "application/json"), (ask.Method, ask.Header("Content-Type"), ask.Header("Accept")));
            var form = Form(ask.Body!.Text());
            lock (Asked) Asked.Add((ask.Url.AbsoluteUri, form));
            return answer(form);
        }
    }

    private static Dictionary<string, string> Form(string text) => text.Split('&').Select(part => part.Split('=', 2)).ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1]));

    private static HttpReply Say(object body, int status = 200) => new(status, HttpAsk.Table(("Content-Type", "application/json")), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(body));

    private static HttpReply Token(string access, string? refresh = null, int? left = 7200) => Say(new { access_token = access, refresh_token = refresh, expires_in = left, token_type = "bearer" });

    private static Service The(string id) => Services.Find(id)!;

    private static readonly HttpClient Browser = new();

    private static Task<HttpResponseMessage> Visit(string redirect, string query) => Browser.GetAsync($"{redirect.Replace("localhost", "127.0.0.1")}?{query}");

    private static bool IsShut(string address)
    {
        using var caller = new TcpClient();
        try
        {
            caller.Connect(IPAddress.Loopback, new Uri(address).Port);
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }

    // 网页

    [Theory, InlineData("onedrive"), InlineData("dropbox"), InlineData("gitlab")]
    public async Task 在网页上登录(string id)
    {
        var service = The(id);
        IReadOnlyDictionary<string, string> page = new Dictionary<string, string>();
        var clerk = new Clerk(form =>
        {
            Assert.Equal(("authorization_code", "授权码", "我的应用", page["redirect_uri"]), (form["grant_type"], form["code"], form["client_id"], form["redirect_uri"]));
            Assert.Equal(page["code_challenge"], Tokens.Challenge(form["code_verifier"]));
            Assert.InRange(form["code_verifier"].Length, 43, 128);
            return Token("新的", "续的");
        });
        Task? visiting = null;
        var grant = await new SignIn(clerk).Browser(service, " 我的应用 ", url =>
        {
            Assert.StartsWith(service.Authorize + "?", url.AbsoluteUri);
            page = Form(url.Query[1..]);
            Assert.Equal(("code", "S256", "我的应用", service.Scope), (page["response_type"], page["code_challenge_method"], page["client_id"], page["scope"]));
            visiting = Visiting(page);
            return Task.CompletedTask;
        }, CancellationToken.None);
        await visiting!;
        Assert.Equal((id, "新的", "续的"), (grant.ServiceId, grant.Inside.Access, grant.Inside.Refresh));
        Assert.Equal([service.Token], clerk.Asked.Select(one => one.Url));
        Assert.Equal(id == "onedrive", !page["redirect_uri"].EndsWith('/'));
        Assert.True(IsShut(page["redirect_uri"]));

        static async Task Visiting(IReadOnlyDictionary<string, string> page)
        {
            var redirect = page["redirect_uri"];
            // 浏览器先开一条不说话的，别的程序也来敲门，都不能把真的那一次挤掉。
            using var idle = new TcpClient();
            await idle.ConnectAsync(IPAddress.Loopback, new Uri(redirect).Port);
            Assert.Equal(HttpStatusCode.NotFound, (await Visit(redirect, "code=evil&state=guess")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Visit(redirect, "code=evil")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Visit(redirect.TrimEnd('/') + "/favicon.ico", $"code=evil&state={page["state"]}")).StatusCode);
            var done = await Visit(redirect, $"code={Uri.EscapeDataString("授权码")}&state={page["state"]}");
            Assert.Equal((HttpStatusCode.OK, "no-store"), (done.StatusCode, done.Headers.CacheControl?.ToString()));
            var text = await done.Content.ReadAsStringAsync();
            Assert.Contains("登录好了", text);
            Assert.DoesNotContain("授权码", text);
        }
    }

    /// <summary>授权码已经到手，只是网页没写回去（人手快，关掉了那一页）：登录还是成了。</summary>
    [Fact]
    public async Task 网页没收完也登得上()
    {
        // 别的系统上，对面断了写的时候不一定马上知道。
        if (!OperatingSystem.IsLinux()) return;
        for (var turn = 0; turn < 20; turn++)
        {
            var clerk = new Clerk(_ => Token("新的", "续的"));
            var grant = await new SignIn(clerk) { Patience = TimeSpan.FromSeconds(3) }.Browser(The("onedrive"), "a", async url =>
            {
                var page = Form(url.Query[1..]);
                var back = new Uri(page["redirect_uri"]);
                using var caller = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { LingerState = new LingerOption(true, 0) };
                await caller.ConnectAsync(IPAddress.Loopback, back.Port);
                await caller.SendAsync(Encoding.ASCII.GetBytes($"GET {back.AbsolutePath}?code=abc&state={Uri.EscapeDataString(page["state"])} HTTP/1.1\r\nHost: localhost\r\n\r\n"));
                caller.Close();
            }, CancellationToken.None);
            Assert.Equal("新的", grant.Inside.Access);
        }
    }

    [Fact]
    public async Task 每次的记号和验证码都不一样()
    {
        var seen = new HashSet<string>();
        for (var turn = 0; turn < 3; turn++)
        {
            await Assert.ThrowsAsync<Trouble>(() => new SignIn(new Nowhere()).Browser(The("onedrive"), "a", url =>
            {
                var page = Form(url.Query[1..]);
                Assert.True(seen.Add(page["state"]) && seen.Add(page["code_challenge"]));
                return Visit(page["redirect_uri"], $"error=access_denied&state={page["state"]}");
            }, CancellationToken.None));
        }
    }

    [Theory, InlineData("access_denied", TroubleCode.Cancelled, "没有同意登录"), InlineData("invalid_scope", TroubleCode.BadCredentials, "要重新登录（invalid_scope）")]
    [InlineData("%3Cscript%3E", TroubleCode.BadCredentials, "要重新登录")]
    public async Task 网页上点了不同意(string error, TroubleCode code, string say)
    {
        var said = "";
        var trouble = await Assert.ThrowsAsync<Trouble>(() => new SignIn(new Nowhere()).Browser(The("onedrive"), "a", async url =>
        {
            var page = Form(url.Query[1..]);
            said = await (await Visit(page["redirect_uri"], $"error={error}&error_description={Hidden}&state={page["state"]}")).Content.ReadAsStringAsync();
        }, CancellationToken.None));
        Assert.Equal((code, say), (trouble.Code, trouble.Message));
        Assert.Contains("没有登录", said);
        Assert.DoesNotContain("<script>alert", said);
    }

    [Fact]
    public async Task 一直没回来就不等了端口也还回去()
    {
        var at = "";
        Func<Uri, Task> open = url =>
        {
            at = Form(url.Query[1..])["redirect_uri"];
            return Task.CompletedTask;
        };
        Assert.Equal(TroubleCode.Slow, (await Assert.ThrowsAsync<Trouble>(() => new SignIn(new Nowhere()) { Patience = TimeSpan.FromMilliseconds(80) }.Browser(The("onedrive"), "a", open, CancellationToken.None))).Code);
        Assert.True(IsShut(at));
        using var stop = new CancellationTokenSource(80);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SignIn(new Nowhere()).Browser(The("onedrive"), "a", open, stop.Token));
        Assert.True(IsShut(at));
        // 浏览器都打不开的，原因照原样说，也不占着端口。
        Assert.Equal("打不开", (await Assert.ThrowsAsync<InvalidOperationException>(() => new SignIn(new Nowhere()).Browser(The("onedrive"), "a", url =>
        {
            open(url);
            throw new InvalidOperationException("打不开");
        }, CancellationToken.None))).Message);
        Assert.True(IsShut(at));
    }

    [Fact]
    public async Task 端口被占着说得出来()
    {
        var port = new Uri(The("gitlab").Redirects!.Windows).Port;
        using var other = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        other.Start();
        var trouble = await Assert.ThrowsAsync<Trouble>(() => new SignIn(new Nowhere()).Browser(The("gitlab"), "a", _ => Task.CompletedTask, CancellationToken.None));
        Assert.Contains($"{port}", trouble.Message);
    }

    [Theory, InlineData(null), InlineData("  ")]
    public async Task 没有应用编号的不去打扰(string? app)
    {
        var trouble = await Assert.ThrowsAsync<Trouble>(() => new SignIn(new Nowhere()).Browser(The("onedrive"), app, _ => throw new InvalidOperationException(), CancellationToken.None));
        Assert.Equal("还没有填 OneDrive 的应用编号", trouble.Message);
        Assert.Contains("GitHub", (await Assert.ThrowsAsync<Trouble>(() => new SignIn(new Nowhere()).Code(The("github"), app, CancellationToken.None))).Message);
    }

    // 设备码

    [Fact]
    public async Task 填几位字登录()
    {
        var (now, pauses, turns) = (DateTimeOffset.UnixEpoch, new List<double>(), 0);
        var clerk = new Clerk(form => !form.ContainsKey("device_code")
            ? Say(new { device_code = Hidden, user_code = "WDJB-MJHT", verification_uri = "https://github.com/login/device", expires_in = 900, interval = 5 })
            : ++turns switch
            {
                1 => Say(new { error = "authorization_pending" }),
                2 => Say(new { error = "slow_down", interval = 10 }),
                3 => throw new Trouble(TroubleCode.Offline, "断网"),
                4 => new HttpReply(502),
                5 => Say(new { error = "authorization_pending" }, 400),
                _ => Token("新的", null, null),
            });
        var sign = new SignIn(clerk)
        {
            Now = () => now, Rest = (time, _) =>
            {
                pauses.Add(time.TotalSeconds);
                now += time;
                return Task.CompletedTask;
            },
        };
        var code = await sign.Code(The("github"), "我的", CancellationToken.None);
        Assert.Equal(("WDJB-MJHT", "https://github.com/login/device", "WDJB-MJHT"), (code.Words, code.Page.AbsoluteUri, $"{code}"));
        var grant = await sign.Wait(code, CancellationToken.None);
        Assert.Equal(("新的", null, null), (grant.Inside.Access, grant.Inside.Refresh, grant.Inside.Until));
        Assert.Equal([5, 5, 10, 10, 10, 10], pauses);
        Assert.Equal([The("github").Device!, .. Enumerable.Repeat(The("github").Token, 6)], clerk.Asked.Select(one => one.Url));
    }

    [Theory, InlineData("access_denied", TroubleCode.Cancelled), InlineData("expired_token", TroubleCode.Slow), InlineData("pending_forever", TroubleCode.BadCredentials), InlineData("authorization_pending", TroubleCode.Slow)]
    public async Task 填几位字没登成(string error, TroubleCode code)
    {
        var now = DateTimeOffset.UnixEpoch;
        var sign = new SignIn(new Clerk(_ => Say(new { error, error_description = Hidden })))
        {
            Now = () => now, Rest = (time, _) =>
            {
                now += time;
                return Task.CompletedTask;
            },
        };
        var trouble = await Assert.ThrowsAsync<Trouble>(() => sign.Wait(new DeviceCode("A-B", new Uri("https://github.com/login/device"), now.AddMinutes(15)) { Service = The("github"), App = "a", Code = Hidden }, CancellationToken.None));
        Assert.Equal(code, trouble.Code);
        Assert.DoesNotContain(Hidden, $"{trouble}");
    }

    // 换令牌

    private const long At = 1_800_000_000;

    private static string Grant(string access, string? refresh, long? left) => new Grant(new Grant.Shape("gitlab", "我的", access, refresh, left is { } time ? At + time : null)).Secret;

    private static SignIn Office(Clerk clerk) => new(clerk) { Now = () => DateTimeOffset.FromUnixTimeSeconds(At) };

    /// <summary>几处一起来要，只换一次；换到的先存好，谁都拿不到还没存的。</summary>
    [Fact]
    public async Task 快到期的先换只有一个在换()
    {
        var gate = new TaskCompletionSource();
        var clerk = new Clerk(form =>
        {
            Assert.Equal(("refresh_token", "续一", "我的"), (form["grant_type"], form["refresh_token"], form["client_id"]));
            return Token("二", "续二");
        }) { Before = () => gate.Task };
        var stored = new List<string>();
        var key = new Key(Grant("一", "续一", 200), Office(clerk));
        key.Store = secret =>
        {
            Thread.Sleep(50);
            stored.Add(secret);
        };
        var all = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            var access = await key.Ready(CancellationToken.None);
            return (access, stored.Count);
        })).ToList();
        await Task.Delay(30);
        gate.SetResult();
        Assert.All(await Task.WhenAll(all), one => Assert.Equal(("二", 1), one));
        Assert.Single(clerk.Asked);
        Assert.Equal("续二", Markio.Grant.Of(stored.Single())!.Inside.Refresh);
        Assert.Equal(At + 7200, Markio.Grant.Of(key.Secret)!.Inside.Until);
        // 被退回来的是换之前的那一个，不用再换。
        Assert.Equal("二", await key.Again("一", CancellationToken.None));
        Assert.Single(clerk.Asked);
    }

    /// <summary>几个请求一起被退回来：只换一次，都拿到新的，也只存一次。</summary>
    [Fact]
    public async Task 几个一起被退回来只换一次()
    {
        var gate = new TaskCompletionSource();
        var (clerk, stored) = (new Clerk(_ => Token("二", "续二")) { Before = () => gate.Task }, 0);
        var key = new Key(Grant("一", "续一", 5_000), Office(clerk)) { Store = _ => Interlocked.Increment(ref stored) };
        var all = Enumerable.Range(0, 20).Select(_ => Task.Run(() => key.Again("一", CancellationToken.None))).ToList();
        await Task.Delay(50);
        gate.SetResult();
        Assert.All(await Task.WhenAll(all), access => Assert.Equal("二", access));
        Assert.Equal((1, 1), (clerk.Asked.Count, stored));
        // 晚到的一个，拿的还是换之前的。
        Assert.Equal("二", await key.Again("一", CancellationToken.None));
        Assert.Single(clerk.Asked);
    }

    /// <summary>几个请求一起等着换，没换成：旧的还能用几分钟，谁都先用着，不是只有头一个。</summary>
    [Theory, InlineData(TroubleCode.Offline), InlineData(TroubleCode.BadServer), InlineData(TroubleCode.Slow)]
    public async Task 换不成的时候一起等的都先用旧的(TroubleCode code)
    {
        foreach (var left in (int[])[200, -1])
        {
            var gate = new TaskCompletionSource();
            var key = new Key(Grant("一", "续一", left), Office(new Clerk(_ => throw new Trouble(code, "没换成")) { Before = () => gate.Task }));
            var all = Enumerable.Range(0, 4).Select(_ => key.Ready(CancellationToken.None)).ToList();
            gate.SetException(new Trouble(code, "没换成"));
            foreach (var one in all)
            {
                if (left > 0) Assert.Equal("一", await one);
                else Assert.Equal(code, (await Assert.ThrowsAsync<Trouble>(() => one)).Code);
            }
        }
    }

    [Fact]
    public async Task 对面不认了换一次()
    {
        var clerk = new Clerk(_ => Token("二", null));
        var key = new Key(Grant("一", "续一", 5_000), Office(clerk));
        Assert.Equal("一", await key.Ready(CancellationToken.None));
        Assert.Equal("二", await key.Again("一", CancellationToken.None));
        // 没给新的续期令牌，接着用原来的。
        Assert.Equal("续一", Markio.Grant.Of(key.Secret)!.Inside.Refresh);
    }

    /// <summary>等的人不等了，换的那一趟也要做完：旧的已经作废，新的丢了就登不上了。</summary>
    [Fact]
    public async Task 等的人走了新的也存得下()
    {
        var gate = new TaskCompletionSource();
        var stored = "";
        var key = new Key(Grant("一", "续一", 0), Office(new Clerk(_ => Token("二", "续二")) { Before = () => gate.Task })) { Store = secret => stored = secret };
        using var stop = new CancellationTokenSource();
        var waiting = key.Ready(stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        gate.SetResult();
        await Handy.Until(() => Task.FromResult(stored.Length > 0));
        Assert.Equal("二", await key.Ready(CancellationToken.None));
    }

    /// <summary>密钥库这会儿写不进去：新的不拿去用，也不丢，下一次先存好再给。</summary>
    [Fact]
    public async Task 存不进去的先不用也不丢()
    {
        var (clerk, isFull, stored) = (new Clerk(_ => Token("二", "续二")), true, "");
        var key = new Key(Grant("一", "续一", 0), Office(clerk));
        key.Store = secret => stored = isFull ? throw new Trouble(TroubleCode.Other, "存不进去") : secret;
        Assert.Equal("存不进去", (await Assert.ThrowsAsync<Trouble>(() => key.Ready(CancellationToken.None))).Message);
        isFull = false;
        Assert.Equal("二", await key.Ready(CancellationToken.None));
        Assert.Contains("续二", System.Text.RegularExpressions.Regex.Unescape(stored));
        Assert.Single(clerk.Asked);
    }

    [Fact]
    public async Task 换不成的时候()
    {
        // 断网，旧的还有几分钟：先用着。
        var away = new Clerk(_ => throw new Trouble(TroubleCode.Offline, "断网"));
        Assert.Equal("一", await new Key(Grant("一", "续一", 100), Office(away)).Ready(CancellationToken.None));
        // 已经过了期：如实说断网，不说要重新登录。
        Assert.Equal(TroubleCode.Offline, (await Assert.ThrowsAsync<Trouble>(() => new Key(Grant("一", "续一", -1), Office(away)).Ready(CancellationToken.None))).Code);
        // 续期令牌不认了。
        var gone = new Clerk(_ => Say(new { error = "invalid_grant", error_description = Hidden }, 400));
        var trouble = await Assert.ThrowsAsync<Trouble>(() => new Key(Grant("一", "续一", 100), Office(gone)).Ready(CancellationToken.None));
        Assert.Equal((TroubleCode.BadCredentials, "要重新登录（invalid_grant）"), (trouble.Code, trouble.Message));
        // 没有续期令牌的、人自己填的，没得换。
        foreach (var secret in (string[])[Grant("一", null, null), "ghp_自己填的"])
        {
            var key = new Key(secret, Office(gone));
            Assert.Null(await key.Again(await key.Ready(CancellationToken.None), CancellationToken.None));
        }
        Assert.Equal(("要重新登录", "账号或令牌不对"), (new Key(Grant("一", null, null), Office(gone)).Rejected().Message, new Key("ghp_1", Office(gone)).Rejected().Message));
    }

    /// <summary>不管服务器怎么回，报的错里都没有令牌、验证码、授权码。</summary>
    [Fact]
    public async Task 报的错里没有秘密()
    {
        HttpReply[] replies =
        [
            new(200, HttpAsk.Table(), Encoding.UTF8.GetBytes($"{{\"access_token\":\"{Hidden}")), new(200, HttpAsk.Table(), Encoding.UTF8.GetBytes(Hidden)), new(200, HttpAsk.Table(), []),
            Say(new { error = Hidden + " " + Hidden, refresh_token = Hidden }, 400), Say(new { error_description = Hidden }, 401), Say(new[] { Hidden }), new(500, HttpAsk.Table(), Encoding.UTF8.GetBytes(Hidden)),
            new(302, HttpAsk.Table(("Location", $"https://evil.example/?code={Hidden}")), []), new(429, HttpAsk.Table(), Encoding.UTF8.GetBytes(Hidden)), Say(new { access_token = 5, refresh_token = new { a = Hidden } }, 403),
        ];
        foreach (var reply in replies)
        {
            var clerk = new Clerk(_ => reply);
            Exception? error = await Record.ExceptionAsync(() => new Key(Grant(Hidden, Hidden, -1), Office(clerk)).Ready(CancellationToken.None));
            if (error is null) continue;
            Assert.IsType<Trouble>(error);
            Assert.DoesNotContain(Hidden, $"{error}");
            // 只问一次，不跟着跳去别处。
            Assert.Equal([The("gitlab").Token], clerk.Asked.Select(one => one.Url));
        }
        var grant = Markio.Grant.Of(Grant(Hidden, Hidden, 0))!;
        Assert.DoesNotContain(Hidden, $"{grant}{grant.Inside}{new DeviceCode("A", new Uri("https://a.example"), default) { Code = Hidden }}{new Key(Hidden, Office(new Clerk(_ => Token("一"))))}");
    }

    // 存放

    /// <summary>装成 Windows 的凭据管理器：一条最多 2560 个字节。</summary>
    private sealed class Tight : ISecretStore
    {
        public Dictionary<string, string> All { get; } = [];
        public int Left { get; set; } = int.MaxValue;

        public string? Secret(string name) => All.GetValueOrDefault(name);

        public void Set(string name, string? secret)
        {
            if (Left-- <= 0) throw new Trouble(TroubleCode.Other, "断电了");
            if (secret is null) All.Remove(name);
            else if (Encoding.UTF8.GetByteCount(secret) > 2_560) throw new Trouble(TroubleCode.Other, "太长了");
            else All[name] = secret;
        }
    }

    [Theory, InlineData(1), InlineData(2_400), InlineData(2_401), InlineData(9_000)]
    public void 长的令牌也存得下(int length)
    {
        var (store, secret) = (new Tight(), string.Concat(Enumerable.Repeat("令牌abc", length))[..length]);
        var vault = new Vault(store);
        vault.Set("一处", secret);
        Assert.Equal(secret, new Vault(store).Secret("一处"));
        vault.Set("一处", secret + "新的");
        Assert.Equal(secret + "新的", vault.Secret("一处"));
        vault.Set("一处", "短的");
        Assert.Equal(["一处"], store.All.Keys);
        vault.Set("一处", null);
        Assert.Empty(store.All);
        Assert.Null(vault.Secret("一处"));
    }

    /// <summary>断在哪一步，读出来的不是旧的就是新的，没有拼了一半的。</summary>
    [Fact]
    public void 存到一半断了还有一份完整的()
    {
        var (old, fresh) = (new string('旧', 3_000), new string('新', 4_000));
        for (var steps = 0; ; steps++)
        {
            var store = new Tight();
            new Vault(store).Set("一处", old);
            store.Left = steps;
            var error = Record.Exception(() => new Vault(store).Set("一处", fresh));
            Assert.Contains(new Vault(store).Secret("一处"), (string[])[old, fresh]);
            if (error is null) break;
        }
    }
}
