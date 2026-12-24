using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>和两家网盘怎么说话：写明的、没写明的默认值，断在一片上，让歇，说的是哪一种不收，令牌给谁。</summary>
public class CloudWireTests : CloudBench
{
    private static bool Opens(HttpAsk ask) => ask.Url.AbsolutePath.EndsWith("/createUploadSession", StringComparison.Ordinal) || ask.Url.AbsolutePath.EndsWith("/upload_session/start", StringComparison.Ordinal);

    // 换掉已经有的

    /// <summary>文档写着，开会话时没写明撞了怎么办的，最后那一片会回 409：替换要写明是替换。</summary>
    [GitFact]
    public async Task 换掉已经有的要写明()
    {
        var server = Cloud(isOne: true);
        var traits = await server.Over(server).Probe(isWriting: true, default);
        Assert.True(traits is { GuardsWrites: true, GuardsRemoval: true, GuardsNewMove: true, CanMove: true, TellsTag: true });
        var one = Device(server);
        one.Put("茶.md", "春茶\n");
        await Fine(one);
        one.Put("茶.md", "春茶一两\n");
        await Fine(one);
        Assert.Equal("春茶一两\n", server.All["茶.md"]);
    }

    /// <summary>怎么都换不掉已经有的：连的时候就说清楚，不说“回应不完整”。</summary>
    [GitFact]
    public async Task 换不掉已经有的连的时候就说清楚()
    {
        var server = Cloud(isOne: true);
        var line = new Meddler(server, (ask, reply) => ask.Url.Host == "up.example" && reply.IsDone ? new HttpReply(409, HttpAsk.Table(), "{\"error\":{\"code\":\"nameAlreadyExists\"}}".Bytes()) : reply);
        var trouble = await Assert.ThrowsAsync<Trouble>(() => server.Over(line).Probe(isWriting: true, default));
        Assert.Contains("409", trouble.Message);
        Assert.DoesNotContain("不完整", trouble.Message);
        Assert.Empty(server.Leftovers);
    }

    // 大的一片一片传

    /// <summary>传到哪一片让歇、服务器出错，歇够了都从断的地方接着，不从头传。</summary>
    [GitTheory, CloudsAnd(429, 503, 500, 502)]
    public async Task 大文件传到一半让歇的歇够了接着传(bool isOne, int status)
    {
        var size = isOne ? 3 * OneDrive.Slice - 1_000 : Dropbox.Large + 3_000_000;
        var data = Noise(size);
        for (var broken = 0; ; broken++)
        {
            var server = Cloud(isOne);
            var one = Device(server);
            await Fine(one);
            one.Disk.Put(data, "录音.m4a");
            long now = 1;
            using var ledger = one.Ledger();
            var engine = new Engine(one.Folder, Paced(server, () => now), ledger, "书房") { Now = one.Clock.Now, Width = 1 };
            var (at, carried, opened) = (0, 0L, 0);
            server.Plan = ask =>
            {
                if (Opens(ask)) opened++;
                if (!FakeCloud.IsWrite(ask)) return null;
                carried += ask.Body!.Length;
                return at++ != broken ? null : status is 429 or 503 ? new Fault.Slow(1, status) : new Fault.Status(status);
            };
            for (var turn = 0; turn < 3; turn++)
            {
                await engine.Run();
                now += 3 * Stopwatch.Frequency;
            }
            var isOver = at <= broken;
            Assert.Equal([("录音.m4a", ContentHash.Of(data))], server.Files.Select(file => (file.Key, ContentHash.Of(file.Value))));
            Assert.True(carried <= size + Math.Max(OneDrive.Slice, Dropbox.Slice), $"第 {broken} 片出事，一共传了 {carried} 个字节");
            // Dropbox 开会话的时候就带着第一片，那一次没成的要再开。
            Assert.True(opened <= (isOne || broken > 0 ? 1 : 2), $"第 {broken} 片出事，开了 {opened} 次");
            if (isOver) return;
        }
    }

    /// <summary>歇着的时候那一篇又改了、对面那份也换了：原来传了一半的不能接着用。</summary>
    [GitTheory, CloudsAnd(false, true)]
    public async Task 歇着的时候变了的从头传(bool isOne, bool isTheirs)
    {
        var size = isOne ? 2 * OneDrive.Slice + 1_000 : Dropbox.Large + 1_000_000;
        var (server, one, two) = await Five(isOne);
        one.Disk.Put(Noise(3_000), "录音.m4a");
        await Fine(one);
        await Fine(two);
        long now = 1;
        using var ledger = one.Ledger();
        var engine = new Engine(one.Folder, Paced(server, () => now), ledger, "书房") { Now = one.Clock.Now, Width = 1 };
        Fine(await engine.Run());
        one.Disk.Put(Noise(size, 7), "录音.m4a");
        var at = 0;
        server.Plan = ask => FakeCloud.IsWrite(ask) && ++at == 2 ? new Fault.Slow(1) : null;
        Assert.Equal(TroubleCode.Busy, (await engine.Run()).Stopped?.Code);
        server.Plan = null;
        now += 3 * Stopwatch.Frequency;
        var (mine, theirs) = (Noise(size, isTheirs ? 7 : 8), Noise(4_000, 9));
        if (isTheirs) server.Put(theirs, "录音.m4a");
        else one.Disk.Put(mine, "录音.m4a");
        for (var turn = 0; turn < 2; turn++) Assert.Null((await engine.Run()).Stopped);
        var all = server.Files.Values.Select(data => ContentHash.Of(data)).ToList();
        Assert.Contains(ContentHash.Of(mine), all);
        if (isTheirs) Assert.Contains(ContentHash.Of(theirs), all);
        else Assert.Equal(6, all.Count);
        await two.Sync();
        await Fine(one);
        Assert.Equal(server.All.Count, one.Disk.All().Count);
    }

    /// <summary>传内容的那个地址不认了，和登录没有关系：只有这一个文件没传成，别的照常，也不叫人重新登录。</summary>
    [GitFact]
    public async Task 上传的地址不认了不算要重新登录()
    {
        var (server, one, _) = await Five(isOne: true);
        one.Disk.Put(Noise(2 * OneDrive.Slice + 1_000), "录音.m4a");
        one.Put("新.md", "新的\n");
        var renewed = 0;
        server.Clerk = _ =>
        {
            renewed++;
            return new HttpReply(400);
        };
        var at = 0;
        server.Plan = ask => ask.Url.Host == "up.example" && ++at == 2 ? new Fault.Status(401) : null;
        var report = await one.Sync();
        Assert.Null(report.Stopped);
        Assert.Contains("没有传完", Assert.Single(report.Troubles).Value);
        Assert.Equal(("录音.m4a", "新的\n", 0), (report.Troubles.Keys.Single(), server.All.GetValueOrDefault("新.md"), renewed));
        await Fine(one);
        Assert.Equal(7, server.All.Count);
    }

    /// <summary>取内容的那个地址也一样：它不认了，不换令牌，也不叫人重新登录，别的照取。</summary>
    [GitFact]
    public async Task 下载的地址不认了不算要重新登录()
    {
        var (server, one, _) = await Five(isOne: true);
        server.Put(Noise(3_000), "图.png");
        server.Put("新的\n", "新.md");
        var renewed = 0;
        server.Clerk = _ =>
        {
            renewed++;
            return new HttpReply(400);
        };
        var first = Once();
        server.Plan = ask => ask.Url.Host == "down.example" && first() ? new Fault.Status(401) : null;
        var report = await one.Sync();
        Assert.Null(report.Stopped);
        Assert.Equal((1, 6, 0), (report.Troubles.Count, one.Disk.All().Count, renewed));
        await Fine(one);
        Same(server, one);
    }

    /// <summary>WebDAV 也有把下载转到别处去的：那里不认，不是这边的密码不对。</summary>
    [Fact]
    public async Task 转到别处去取的不认了不算密码不对()
    {
        var server = new FakeDav();
        server.Put("春茶\n", "一.md");
        server.Put("夏茶\n", "二.md");
        var one = Own(new Rig(server));
        var line = new Meddler(server, (ask, reply) => ask.Url.Host == "down.example" ? new HttpReply(401)
            : ask.Method == "GET" && ask.Url.AbsoluteUri.Contains(Percent.Encode("一.md")) ? new HttpReply(302, HttpAsk.Table(("Location", "https://down.example/1")), []) : reply);
        var report = await one.Sync(over: line);
        Assert.Null(report.Stopped);
        Assert.Contains("down.example", report.Troubles["一.md"]);
        Assert.Equal("夏茶\n", one.Disk.Text("二.md"));
    }

    // 碰不得的

    /// <summary>OneNote 笔记本里面还有文件：整个不碰，里面的也一样，不取下来，更不能替人删掉一个分区。</summary>
    [GitFact]
    public async Task 笔记本里面的也不碰()
    {
        var (server, one, _) = await Five(isOne: true);
        server.Put("分区", "本子/快速笔记.one");
        server.Put("更深的", "本子/分区/深.one");
        // 笔记本自己不算文件夹。
        var line = new Meddler(server, (ask, reply) => ask.Url.Host != "graph.microsoft.com" || !reply.Body.Text().Contains("本子") ? reply
            : reply with { Body = System.Text.RegularExpressions.Regex.Replace(reply.Body.Text(), "\"folder\":\\{\\}(?=[^{}]*(\\{[^{}]*\\}[^{}]*)*\"name\":\"本子\")", "\"package\":{\"type\":\"oneNote\"}").Bytes() });
        var report = await one.Sync(over: line);
        Assert.Equal(["本子"], report.Untouched.Select(it => it.Path));
        Assert.Equal((5, false), (one.Disk.All().Count, Directory.Exists(one.Disk.File("本子"))));
        one.Disk.Put("本地的", "本子/快速笔记.one");
        await one.Sync(over: line);
        File.Delete(one.Disk.File("本子/快速笔记.one"));
        server.ForgetRequests();
        for (var turn = 0; turn < 2; turn++) await one.Sync(over: line);
        Assert.Equal((0, 7), (Count(server, FakeCloud.IsRemoval), server.All.Count));
    }

    // 说的是哪一种不收

    /// <summary>Dropbox 说清楚了为什么不收：没空间、流量用完、没有权限各是各的，几个撞在一起的歇一会儿再来。</summary>
    [GitTheory]
    [InlineData("insufficient_space", TroubleCode.Full, "没有空间")]
    [InlineData("team_folder_insufficient_space", TroubleCode.Full, "没有空间")]
    [InlineData("member_folder_insufficient_space", TroubleCode.Full, "没有空间")]
    [InlineData("insufficient_quota", TroubleCode.Full, "没有空间")]
    [InlineData("team_folder_insufficient_quota", TroubleCode.Full, "没有空间")]
    [InlineData("upload_traffic_limit_reached", TroubleCode.Full, "流量")]
    [InlineData("access_restricted", TroubleCode.NoPermission, "不许")]
    [InlineData("too_many_write_operations", TroubleCode.Busy, "秒再试")]
    [InlineData("operation_suppressed", TroubleCode.BadServer, "operation_suppressed")]
    public async Task Dropbox不收的各有各的说法(string tag, TroubleCode code, string say)
    {
        var (server, one, _) = await Five(isOne: false);
        using var ledger = one.Ledger();
        var body = $"{{\"error_summary\":\"path/{tag}/..\",\"error\":{{\".tag\":\"path\",\"reason\":{{\".tag\":\"{tag}\"}},\"upload_session_id\":\"x\"}}}}";
        var line = new Refusing(server, ask => FakeCloud.IsWrite(ask) || FakeCloud.IsMove(ask) || FakeCloud.IsRemoval(ask) ? body : null);
        var traits = ledger.Traits!;
        foreach (var what in (int[])[0, 1, 2])
        {
            // 说了要歇的，后面的都不问，所以每样另开一个。
            var remote = server.Over(line);
            remote.Use(ledger, isWriting: true);
            await remote.List(default);
            var old = ledger.Bases()["0.md"].Version;
            var error = await Record.ExceptionAsync(() => what switch
            {
                0 => remote.Write("新的".Bytes(), "新.md", null, traits, default),
                1 => remote.Move("0.md", "二.md", old, traits, default),
                _ => remote.Remove("0.md", old, traits, default),
            });
            var trouble = Trouble.Of(error!, "");
            Assert.Equal(code, trouble.Code);
            Assert.Contains(say, trouble.Message);
            Assert.DoesNotContain("（path）", trouble.Message);
            Assert.Equal(code == TroubleCode.Busy, trouble.Wait is not null);
            // 明说没收的才算没收。
            Assert.Equal(code != TroubleCode.Busy, error is Refused);
        }
    }

    /// <summary>不往对面送，直接回 409 和这一段。空的照常送。</summary>
    private sealed class Refusing(FakeCloud server, Func<HttpAsk, string?> body) : ITransport
    {
        public Task<HttpReply> Send(HttpAsk ask, CancellationToken cancel) => body(ask) is { } text ? Task.FromResult(new HttpReply(409, HttpAsk.Table(), text.Bytes())) : server.Send(ask, cancel);
    }

    /// <summary>这个月的流量用完了：大的不一趟一趟地白传。</summary>
    [GitFact]
    public async Task 流量用完了大的不白传()
    {
        var (server, one, _) = await Five(isOne: false);
        one.Disk.Put(Noise(3 << 20), "录音.m4a");
        var sent = 0;
        var line = new Refusing(server, ask =>
        {
            if (!FakeCloud.IsWrite(ask)) return null;
            sent++;
            return "{\"error\":{\".tag\":\"path\",\"reason\":{\".tag\":\"upload_traffic_limit_reached\"}}}";
        });
        using var ledger = one.Ledger();
        var engine = new Engine(one.Folder, server.Over(line), ledger, "书房") { Now = one.Clock.Now };
        for (var turn = 0; turn < 5; turn++) Assert.Contains("流量", (await engine.Run()).Troubles["录音.m4a"]);
        Assert.InRange(sent, 1, 2);
    }

    // 一次一个地写

    /// <summary>几个一起写会被拦下来：不管同时忙几篇，写、删、挪都排着队。</summary>
    [GitFact]
    public async Task 一次只写一个()
    {
        var server = Own(new FakeCloud(isOne: false) { IsLocking = true });
        var one = Device(server, width: 4);
        for (var at = 0; at < 24; at++) one.Put($"{at}.md", $"第 {at} 篇\n");
        await Fine(one);
        for (var at = 0; at < 4; at++) File.Delete(one.Disk.File($"{at}.md"));
        for (var at = 4; at < 8; at++) Move(one, $"{at}.md", $"搬过/{at}.md");
        for (var at = 8; at < 16; at++) one.Put($"{at}.md", $"改过 {at}\n");
        await Fine(one);
        Same(server, one);
        Assert.Equal(20, server.All.Count);
    }

    // 令牌只给登录的那一家

    /// <summary>人自己填的密码，绝不当成令牌送给网盘。</summary>
    [GitTheory, Clouds]
    public async Task 自己填的密码不送给网盘(bool isOne)
    {
        var server = Cloud(isOne);
        var remote = server.Origin.Remote("自己填的密码", server)!;
        foreach (var work in (Func<Task>[])[() => remote.List(default), () => ((IBrowsing)remote).Folders(default), () => remote.Probe(isWriting: true, default)])
        {
            Assert.Equal(TroubleCode.BadCredentials, (await Assert.ThrowsAsync<Trouble>(work)).Code);
        }
        Assert.Empty(server.Requests);
    }

    // 假的对面自己

    /// <summary>假的对面要和文档一样挑剔，不然 Core 里写错了也试不出来。</summary>
    [GitFact]
    public async Task 假的对面照文档挑剔()
    {
        var (one, box) = (Cloud(isOne: true), Cloud(isOne: false));
        const string graph = "https://graph.microsoft.com/v1.0/me/drive/items/";
        Task<HttpReply> Ask(FakeCloud server, string method, string url, string body, params ReadOnlySpan<(string, string)> headers)
        {
            var table = HttpAsk.Table(headers);
            table["Authorization"] = "Bearer T1";
            return server.Send(new HttpAsk(method, Percent.Exact(url)!, table, body.Bytes()), default);
        }
        // 开会话没写明是替换的，最后回 409。
        one.Put("旧的\n", "茶.md");
        var opened = await Ask(one, "POST", $"{graph}{one.IdOf("茶.md")}/createUploadSession", "{}");
        var url = JsonNode.Parse(opened.Body)!["uploadUrl"]!.GetValue<string>();
        Assert.Equal(409, (await one.Send(new HttpAsk("PUT", Percent.Exact(url)!, HttpAsk.Table(("Content-Range", "bytes 0-5/6")), "新的".Bytes()), default)).Status);
        Assert.Equal("旧的\n", one.All["茶.md"]);
        // 不收的名字，建文件夹、改名都不收。
        foreach (var name in (string[])["a:b", "CON", " 空", "~$x"])
        {
            Assert.Equal(400, (await Ask(one, "POST", $"{graph}{one.Folder}/children", $"{{\"name\":\"{name}\",\"folder\":{{}}}}")).Status);
            Assert.Equal(400, (await Ask(one, "PATCH", graph + one.IdOf("茶.md"), $"{{\"name\":\"{name}\"}}")).Status);
        }
        // 写在头里的参数只能是 ASCII，分片的那几步也一样；不认识的字段、写错的类型不收。
        const string files = "https://content.dropboxapi.com/2/files/", api = "https://api.dropboxapi.com/2/files/";
        var started = await Ask(box, "POST", files + "upload_session/start", "一", ("Dropbox-API-Arg", "{\"close\":false}"), ("Content-Type", "application/octet-stream"));
        var session = JsonNode.Parse(started.Body)!["session_id"]!.GetValue<string>();
        Assert.Equal(400, (await Ask(box, "POST", files + "upload_session/finish", "二", ("Content-Type", "application/octet-stream"),
            ("Dropbox-API-Arg", $"{{\"cursor\":{{\"session_id\":\"{session}\",\"offset\":3}},\"commit\":{{\"path\":\"/笔记/录音.m4a\",\"mode\":\"add\"}}}}"))).Status);
        Assert.Equal(400, (await Ask(box, "POST", files + "upload", "一", ("Content-Type", "application/octet-stream"), ("Dropbox-API-Arg", "{\"path\":\"/a.md\",\"strictconflict\":true}"))).Status);
        Assert.Equal(400, (await Ask(box, "POST", api + "list_folder", "{\"path\":\"/\"}", ("Content-Type", "application/json"))).Status);
        Assert.Equal(400, (await Ask(box, "POST", api + "list_folder", "{\"path\":\"\"}", ("Content-Type", "text/plain"))).Status);
        Assert.Equal(400, (await box.Send(new HttpAsk("POST", new Uri("https://notify.dropboxapi.com/2/files/list_folder/longpoll"), HttpAsk.Table(("Content-Type", "application/json")), "{\"timeout\":5}".Bytes()), default)).Status);
    }
}
