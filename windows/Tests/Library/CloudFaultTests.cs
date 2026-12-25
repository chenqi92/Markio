using Xunit;

namespace Markio.Tests.Library;

/// <summary>对着假的 OneDrive、Dropbox 出各种岔子。每一条都说清楚两边最后各剩什么。</summary>
public class CloudFaultTests : CloudBench
{
    /// <summary>新写的一篇、改过的一篇、删的一篇、改名的一篇。</summary>
    private static Dictionary<string, string> Stir(Rig device)
    {
        device.Put("新.md", "新的一篇\n");
        device.Put("0.md", "写在前面\n\n" + Handy.Lines(0, 6));
        File.Delete(device.Disk.File("1.md"));
        Move(device, "2.md", "二.md");
        return new Dictionary<string, string>
        {
            ["新.md"] = "新的一篇\n", ["0.md"] = "写在前面\n\n" + Handy.Lines(0, 6), ["二.md"] = Handy.Lines(20, 26), ["3.md"] = Handy.Lines(30, 36), ["4.md"] = Handy.Lines(40, 46),
        };
    }

    /// <summary>每一步都轮流来一遍：第几个请求出事。</summary>
    private async Task EveryStep(bool isOne, Fault fault)
    {
        // 顺顺当当要问几次，就试几次，再多试一次确认到头了。
        for (var broken = 0; ; broken++)
        {
            var (server, one, two) = await Five(isOne);
            var want = Stir(one);
            var asked = 0;
            server.Plan = _ => asked++ == broken ? fault : null;
            await one.TrySync();
            server.Plan = null;
            var isOver = asked <= broken;
            // 断的那一下，本地一样都不会少，也不会多出来。
            Handy.Same(want, one.Disk.All());
            for (var turn = 0; turn < 3; turn++) await one.TrySync();
            await Fine(one);
            await Fine(two);
            Same(server, one, two);
            Handy.Same(want, server.All);
            Assert.True((await one.Sync()) is { DidWork: false }, $"第 {broken} 个请求断了以后停不下来");
            if (isOver) return;
        }
    }

    /// <summary>做成了没等到回音：不写第二遍，不留副本，不把刚写的当成别人删的。</summary>
    [GitTheory, Clouds]
    public Task 哪一步丢了回音都只算一次(bool isOne) => EveryStep(isOne, new Fault.ReplyLost());

    [GitTheory, Clouds]
    public Task 哪一步没送到都再来一次(bool isOne) => EveryStep(isOne, new Fault.Lost());

    [GitTheory, Clouds]
    public Task 哪一步回了登录页都不当真(bool isOne) => EveryStep(isOne, new Fault.Login());

    [GitTheory, Clouds]
    public Task 哪一步服务器出错都再来一次(bool isOne) => EveryStep(isOne, new Fault.Status(500));

    /// <summary>回应只来了前半截，在真的网络上断的。</summary>
    [GitTheory, InlineData(true, 1), InlineData(true, 60), InlineData(false, 1), InlineData(false, 60)]
    public async Task 哪一步回应断在半截(bool isOne, int bytes)
    {
        for (var skip = 0; skip < 9; skip++)
        {
            var (server, one, two) = await Five(isOne);
            two.Put("4.md", Handy.Lines(40, 46) + "手机加的\n");
            two.Put("手机的.md", Handy.Lines(60, 90));
            await Fine(two);
            var want = Stir(one);
            await server.Break(new { cut = bytes, skip });
            await one.TrySync();
            // 没有半截的文件落到本地。
            foreach (var (path, text) in one.Disk.All()) Assert.Contains(text, (string[])[want.GetValueOrDefault(path) ?? "", server.All.GetValueOrDefault(path) ?? ""]);
            for (var turn = 0; turn < 2; turn++) await one.TrySync();
            await Fine(one);
            await Fine(two);
            Same(server, one, two);
            (want["4.md"], want["手机的.md"]) = (Handy.Lines(40, 46) + "手机加的\n", Handy.Lines(60, 90));
            Handy.Same(want, server.All);
        }
    }

    /// <summary>没等到回音，接着人又写了，别处也写了：认得出是自己写过的，三处的字都在，哪一句都不写两遍。</summary>
    [GitTheory, CloudsAnd(true, false)]
    public async Task 没等到回音又都接着写(bool isOne, bool isWritten)
    {
        var (server, one, two) = await Five(isOne);
        one.Put("0.md", "改过了\n\n" + one.Disk.Text("0.md"));
        one.Put("新.md", "新的一篇\n");
        var isOut = false;
        server.Plan = ask =>
        {
            if (isOut) return new Fault.Lost();
            if (!FakeCloud.IsWrite(ask)) return null;
            isOut = true;
            return isWritten ? new Fault.ReplyLost() : new Fault.Lost();
        };
        Assert.NotEmpty((await one.Sync()).Troubles);
        one.Put("0.md", one.Disk.Text("0.md") + "\n书房接着写的\n");
        server.Plan = null;
        await Fine(two);
        two.Put("0.md", "手机写在最前面\n\n" + two.Disk.Text("0.md"));
        await Fine(two);
        for (var turn = 0; turn < 2; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        Same(server, one, two);
        Assert.Equal(6, server.All.Count);
        foreach (var said in (string[])["手机写在最前面", "改过了", Handy.Lines(0, 6), "书房接着写的"]) Assert.Equal(2, server.All["0.md"].Split(said).Length);
    }

    // 对面先变了

    /// <summary>传的前一刻别人先写了、先删了、先占了名字：不盖，看过别人的再写。</summary>
    /// <param name="how">0 别人改了同一篇，1 别人删了它，2 别人先建了同名的新文件，3 我要删的别人刚改过，4 我要改成的名字别人刚占了，5 我正给它改名别人刚改过。</param>
    [GitTheory, CloudsAnd(0, 1, 2, 3, 4, 5)]
    public async Task 传的前一刻别人先动了(bool isOne, int how)
    {
        var (server, one, two) = await Five(isOne);
        var theirs = "别人写在最前面\n\n" + Handy.Lines(0, 6);
        switch (how)
        {
            case 0 or 1: one.Put("0.md", Handy.Lines(0, 6) + "书房加的\n"); break;
            case 2: one.Put("新.md", "书房的\n"); break;
            case 3: File.Delete(one.Disk.File("0.md")); break;
            default: Move(one, "0.md", "新.md"); break;
        }
        var first = Once();
        server.Plan = ask =>
        {
            if (server.IsList(ask) || FakeCloud.IsRead(ask) || ask.Method == "GET" || !first()) return null;
            if (how == 1) server.Delete("0.md");
            else if (how is 2 or 4) server.Put("别人的\n", "新.md");
            else server.Put(theirs, "0.md");
            return null;
        };
        await one.Sync();
        server.Plan = null;
        for (var turn = 0; turn < 2; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        Same(server, one, two);
        var all = string.Concat(server.All.Values);
        switch (how)
        {
            case 0: Assert.Equal(theirs + "书房加的\n", server.All["0.md"]); break;
            case 1: Assert.Equal(Handy.Lines(0, 6) + "书房加的\n", server.All["0.md"]); break;
            case 2:
                Assert.Contains("书房的\n", all);
                Assert.Contains("别人的\n", all);
                break;
            // 删不掉别人刚改过的，拿回来。
            case 3: Assert.Equal(theirs, server.All["0.md"]); break;
            case 4:
                Assert.Contains(Handy.Lines(0, 6), all);
                Assert.Contains("别人的\n", all);
                break;
            default: Assert.Contains("别人写在最前面", all); break;
        }
    }

    /// <summary>OneDrive 的标记自己会长，内容没动：换上新的再试一次就成，不当成有人改过，也不再取一遍。</summary>
    [GitTheory, CombinatorialData(3, 2)]
    public async Task 标记自己长了不当成别人改过(int how, int isMute)
    {
        // 公司的盘列目录时不给只跟内容的那个标记，单独问也不给的，只好拿会自己长的那个去核对。
        var server = Own(new FakeCloud(isOne: true, isWork: true, isMute == 1));
        var (one, two) = (Device(server), Device(server, "手机"));
        for (var at = 0; at < 5; at++) server.Put(Handy.Lines(at * 10, at * 10 + 6), $"{at}.md");
        await Fine(one);
        await Fine(two);
        if (how == 0) one.Put("0.md", "改过了\n");
        else if (how == 1) File.Delete(one.Disk.File("0.md"));
        else Move(one, "0.md", "新.md");
        var first = Once();
        server.ForgetRequests();
        server.Plan = ask =>
        {
            if (ask.Header("If-Match") is not null && first()) server.Bump();
            return null;
        };
        await Fine(one);
        // 自己动的这一台，一个字都不用取回来看。列目录、列一夹都不给的，头一回分不清是谁改的，只好每篇看一眼。
        Assert.InRange(Count(server, FakeCloud.IsRead), 0, isMute * 5);
        for (var turn = 0; turn < 2; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        // 另一台只取真的改过的那一篇。
        if (isMute == 0) Assert.Equal(how == 0 ? 1 : 0, Count(server, FakeCloud.IsRead));
        Assert.False(first());
        Same(server, one, two);
        Assert.Equal(how == 1 ? 4 : 5, server.All.Count);
        Assert.DoesNotContain(server.All.Keys, path => path.Contains('（'));
        // 单独问到过的，以后标记再怎么长都不用取。刚从对面取来的那一篇，还差问一次。
        for (var turn = 0; turn < 2; turn++)
        {
            server.Bump();
            server.ForgetRequests();
            foreach (var device in (Rig[])[one, two]) await Fine(device);
            Assert.InRange(Count(server, FakeCloud.IsRead), 0, turn == 0 ? isMute : 0);
        }
    }

    /// <summary>公司的盘：标记长了、内容没变的，单独问一句就知道，不重新取；自己传的也不取回来。</summary>
    [GitFact]
    public async Task 公司的盘标记长了不重新取()
    {
        var server = Own(new FakeCloud(isOne: true, isWork: true));
        var one = Device(server);
        for (var at = 0; at < 5; at++) one.Put($"{at}.md", Handy.Lines(at * 10, at * 10 + 6));
        // 一直开着的。
        using var ledger = one.Ledger();
        var engine = new Engine(one.Folder, server.Over(server), ledger, "书房") { Now = one.Clock.Now };
        Fine(await engine.Run());
        server.ForgetRequests();
        Fine(await engine.Run());
        // 只是换个地方，标记也会长。
        server.Move("0.md", "搬过.md");
        Fine(await engine.Run());
        Assert.Equal(0, Count(server, FakeCloud.IsRead));
        Same(server, one);
        Assert.Empty(one.Folder.Trashed());
    }

    // 歇一会儿

    /// <summary>哪一步说太快了，都照它说的歇：这一趟马上停，歇够以前一个请求都不再发，两边都没动坏。</summary>
    [GitTheory, CloudsAnd("list 429", "read 429", "write 429", "remove 429", "move 429", "list 503", "read 503", "write 503", "remove 503", "move 503")]
    public async Task 说太快了整处都歇(bool isOne, string how)
    {
        var (step, status) = (how[..^4], int.Parse(how[^3..]));
        var (server, one, two) = await Five(isOne);
        for (var at = 0; at < 5; at++) two.Put($"手机{at}.md", $"手机写的 {at}\n");
        await Fine(two);
        var want = Stir(one);
        bool Is(HttpAsk ask) => step switch
        {
            "list" => server.IsList(ask), "read" => FakeCloud.IsRead(ask), "write" => FakeCloud.IsWrite(ask), "remove" => FakeCloud.IsRemoval(ask), _ => FakeCloud.IsMove(ask),
        };
        long now = 1;
        using var ledger = one.Ledger();
        var remote = Paced(server, () => now);
        var engine = new Engine(one.Folder, remote, ledger, "书房") { Now = one.Clock.Now, Width = 1 };
        server.ForgetRequests();
        server.Plan = ask => Is(ask) ? new Fault.Slow(7, status) : null;
        var trouble = step == "list" ? await Assert.ThrowsAsync<Trouble>(() => engine.Run()) : (await engine.Run()).Stopped;
        Assert.Equal((TroubleCode.Busy, TimeSpan.FromSeconds(7)), (trouble!.Code, trouble.Wait));
        Assert.Equal($"{(isOne ? "OneDrive" : "Dropbox")} 让歇一会儿，过 7 秒再试", trouble.Message);
        // 说了就停，没有接着敲门。
        Assert.True(Is(server.Requests[^1]));
        Assert.Equal(1, Count(server, Is));
        foreach (var path in want.Keys) Assert.Equal(want[path], one.Disk.Text(path));

        // 还差两秒的时候再叫它，也一个请求都不发，还要歇几秒说得准。
        server.Plan = null;
        server.ForgetRequests();
        now += (long)(5.0 * System.Diagnostics.Stopwatch.Frequency);
        trouble = await Assert.ThrowsAsync<Trouble>(() => engine.Run());
        Assert.Equal(TimeSpan.FromSeconds(2), trouble.Wait);
        Assert.Empty(server.Requests);

        now += (long)(2.1 * System.Diagnostics.Stopwatch.Frequency);
        for (var turn = 0; turn < 2; turn++) Fine(await engine.Run());
        await Fine(two);
        Same(server, one, two);
        Assert.Equal(want.Count + 5, server.All.Count);
    }

    /// <summary>没说歇多久的，一次比一次久；几个一起被挡回来的只算一次；时间写成时刻的也认；人把钟拨回去不会多歇。</summary>
    [Fact]
    public void 没说歇多久的一次比一次久()
    {
        long now = 1;
        var breather = new Breather("OneDrive") { Clock = () => now };
        var waits = new List<double>();
        for (var turn = 0; turn < 9; turn++)
        {
            waits.Add(breather.Take(null).Wait!.Value.TotalSeconds);
            // 同时发出去的另外三个也被挡回来了。
            for (var same = 0; same < 3; same++) Assert.Equal(waits[^1], breather.Take(null).Wait!.Value.TotalSeconds);
            Assert.Throws<Trouble>(breather.Check);
            now += (long)(waits[^1] * System.Diagnostics.Stopwatch.Frequency) + 1;
            breather.Check();
        }
        Assert.Equal([5, 10, 20, 40, 80, 160, 300, 300, 300], waits);
        // 五分钟里再没说过太快，才从头算。
        now += 301 * System.Diagnostics.Stopwatch.Frequency;
        Assert.Equal(5, breather.Take(null).Wait!.Value.TotalSeconds);
        // 说得再久，也隔六个小时去看一眼。
        Assert.Equal(6 * 3_600, breather.Take(TimeSpan.FromDays(30)).Wait!.Value.TotalSeconds);
    }

    // 目录

    /// <summary>说自己什么都没有、只说了一半的：一篇都不删，好了照常。</summary>
    [GitTheory, Clouds]
    public async Task 目录没列全的时候不删(bool isOne)
    {
        var (server, one, _) = await Five(isOne);
        server.Delete("0.md");
        server.Put("别人的\n", "别的.md");
        var here = one.Disk.All();
        foreach (var fault in (Fault[])[new Fault.HalfList(), new Fault.Login(), new Fault.Lost(), new Fault.Status(500)])
        {
            server.Plan = ask => server.IsList(ask) ? fault : null;
            Assert.Null(await one.TrySync());
            Handy.Same(here, one.Disk.All());
        }
        server.Plan = null;
        await Fine(one);
        Same(server, one);
        Assert.Equal(["0.md"], one.Folder.Trashed().Select(gone => gone.Path));
    }

    /// <summary>回应好好的，就是没说后面还有没有：算没说完，不能当成列全了。</summary>
    [GitTheory, Clouds]
    public async Task 没说有没有后面的当成没说完(bool isOne)
    {
        var (server, one, _) = await Five(isOne);
        server.Put("别人的\n", "别的.md");
        var here = one.Disk.All();
        var line = new Meddler(server, (ask, reply) => server.IsList(ask) ? reply with { Body = reply.Body.Text().Replace("@odata.", "@别的.").Replace("has_more", "别的").Bytes() } : reply);
        Assert.Equal(TroubleCode.BadServer, (await Assert.ThrowsAsync<Trouble>(() => one.Sync(over: line))).Code);
        Handy.Same(here, one.Disk.All());
        await Fine(one);
        Same(server, one);
    }

    /// <summary>第一次列到一半断了：什么都没记，下次从头来，不会以为没列到的是被删了。</summary>
    [GitTheory, Clouds]
    public async Task 头一次列到一半断了(bool isOne)
    {
        var server = Cloud(isOne);
        for (var at = 0; at < 14; at++) server.Put($"第 {at} 篇\n", $"{at}.md");
        var device = Device(server);
        for (var at = 0; at < 4; at++) device.Put($"{at}.md", $"第 {at} 篇\n");
        for (var good = 0; good < 3; good++)
        {
            var seen = 0;
            server.Plan = ask => server.IsList(ask) && ++seen > good + (isOne ? 0 : 1) ? new Fault.Lost() : null;
            Assert.Null(await device.TrySync());
            Assert.Equal(4, device.Disk.All().Count);
            using var ledger = device.Ledger();
            Assert.Empty(ledger.Things());
            Assert.Null(ledger.Fact(Ledger.MarkerFact));
        }
        server.Plan = null;
        await Fine(device);
        Same(server, device);
        Assert.Equal(14, server.All.Count);
    }

    /// <summary>上次问到的地方作废了：从头列完整再比。离开这阵子真删了的照删，没删的一篇都不能少。</summary>
    [GitTheory, CloudsAnd(1, 2)]
    public async Task 标记作废了从头列(bool isOne, int times)
    {
        var (server, one, _) = await Five(isOne);
        // 自己传的那几篇，再看一遍才进目录的记录。
        await Fine(one);
        server.Delete("0.md");
        server.Put("别人的\n", "别的.md");
        one.Put("1.md", Handy.Lines(10, 16) + "书房加的\n");
        using (var ledger = one.Ledger())
        {
            // 假的那边不认比现在还新的标记。
            ledger.SetFact(Ledger.MarkerFact, isOne ? "https://graph.microsoft.com/v1.0/me/drive/root/delta?token=999999" : "999999|1|/笔记");
        }
        // 从头列着列着又作废一次，再从头。
        var left = times - 1;
        var line = new Meddler(server, (ask, reply) =>
        {
            if (!server.IsList(ask) || reply.Status != 200 || !isOne) return reply;
            if (ask.Url.Query.Contains("token=p") && left-- > 0) return new HttpReply(410, HttpAsk.Table(), "{\"error\":{\"code\":\"resyncChangesUploadDifferences\"}}".Bytes());
            // 从头列的时候，早就删了的提都不会提。
            var page = System.Text.Json.Nodes.JsonNode.Parse(reply.Body)!;
            page["value"]!.AsArray().RemoveAll(item => item!["deleted"] is not null);
            return reply with { Body = page.ToJsonString().Bytes() };
        });
        Fine(await one.Sync(over: line));
        Same(server, one);
        Assert.Equal(["0.md"], one.Folder.Trashed().Select(gone => gone.Path));
        Assert.Equal(5, server.All.Count);
        Assert.Equal(Handy.Lines(10, 16) + "书房加的\n", server.All["1.md"]);
    }

    /// <summary>一直说作废的：说出来，两边都不动，不会一直转。</summary>
    [GitFact]
    public async Task 一直说标记作废就停下来()
    {
        var (server, one, _) = await Five(isOne: true);
        var here = one.Disk.All();
        server.ForgetRequests();
        server.Plan = ask => server.IsList(ask) ? new Fault.Status(410) : null;
        Assert.Equal(TroubleCode.BadServer, (await Assert.ThrowsAsync<Trouble>(() => one.Sync())).Code);
        Assert.Equal(3, server.Requests.Count);
        Handy.Same(here, one.Disk.All());
        server.Plan = null;
        await Fine(one);
        Same(server, one);
    }

    /// <summary>对面被清空：一篇都不删，先问人。说不是的，从本地补回去。</summary>
    [GitTheory, CloudsAnd(true, false)]
    public async Task 对面清空了先问人(bool isOne, bool isGone)
    {
        var (server, one, _) = await Five(isOne);
        var here = one.Disk.All();
        foreach (var path in here.Keys) server.Delete(path);
        var report = await one.Sync();
        Assert.Equal(5, report.Held.Count);
        // 问着的时候又改了一篇，也不算答过。
        one.Put("0.md", here["0.md"] = "问着的时候改了一篇\n");
        report = await one.Sync();
        Assert.Equal(5, report.Held.Count);
        Handy.Same(here, one.Disk.All());
        Assert.Empty(server.All);
        using (var ledger = one.Ledger())
        {
            var engine = new Engine(one.Folder, server.Over(server), ledger, "书房");
            if (isGone) engine.Approve(report.Held);
            else engine.PutBack(report.Held);
        }
        await one.Sync();
        await Fine(one);
        Same(server, one);
        Handy.Same(isGone ? new Dictionary<string, string> { ["0.md"] = "问着的时候改了一篇\n" } : here, server.All);
        Assert.Equal(isGone ? 4 : 0, one.Folder.Trashed().Count);
    }

    /// <summary>整个文件夹没了：不是空的，是找不到。两边都不动；从回收站里放回来就接着同步。</summary>
    [GitTheory, Clouds]
    public async Task 要同步的那个文件夹没了(bool isOne)
    {
        var (server, one, _) = await Five(isOne);
        var here = one.Disk.All();
        one.Put("0.md", here["0.md"] = "改过了\n");
        server.Delete("");
        for (var turn = 0; turn < 2; turn++)
        {
            var trouble = await Assert.ThrowsAsync<Trouble>(() => one.Sync());
            Assert.Equal((TroubleCode.NotFound, $"{(isOne ? "OneDrive" : "Dropbox")} 里找不到这个文件夹了"), (trouble.Code, trouble.Message));
            Handy.Same(here, one.Disk.All());
        }
    }

    // 令牌

    /// <summary>令牌过期：换一次接着做。换回来又不认的，说要重新登录，两边都不动。</summary>
    [GitTheory, CloudsAnd(true, false)]
    public async Task 令牌过期换一次再问(bool isOne, bool isGood)
    {
        var (server, one, two) = await Five(isOne);
        var want = Stir(one);
        server.Token = "T2";
        var asked = new List<string>();
        server.Clerk = form =>
        {
            asked.Add(form);
            return new HttpReply(200, HttpAsk.Table(), $"{{\"access_token\":\"{(isGood ? "T2" : "T3")}\",\"refresh_token\":\"R2\",\"expires_in\":3600}}".Bytes());
        };
        if (isGood)
        {
            await Fine(one);
            // 一处来源里换一次就够了。
            Assert.Single(asked);
            Assert.Contains("refresh_token=R1", asked[0]);
            server.Token = "T1";
            await Fine(two);
            Same(server, one, two);
            Handy.Same(want, server.All);
            return;
        }
        var trouble = await Assert.ThrowsAsync<Trouble>(() => one.Sync());
        Assert.Equal(TroubleCode.BadCredentials, trouble.Code);
        Assert.Single(asked);
        Handy.Same(want, one.Disk.All());
        Assert.Equal(5, server.All.Count);
    }

    // 试本领

    /// <summary>开好了没传完，别人先写了：有的说版本不对，有的干脆说这一次作废了。都算挡住了。</summary>
    [GitTheory, InlineData(409), InlineData(404), InlineData(400)]
    public async Task 开好的那一次作废了也算挡住了(int status)
    {
        var server = Cloud(isOne: true);
        var line = new Meddler(server, (ask, reply) => reply.Status == 412 && ask.Url.Host == "up.example" ? new HttpReply(status) : reply);
        var traits = await server.Over(line).Probe(isWriting: true, default);
        Assert.True(traits is { GuardsWrites: true, GuardsRemoval: true, GuardsNewMove: true, CanMove: true });
        Assert.Empty(server.Leftovers);
    }

    /// <summary>有一样没过，就一样都不靠它：写之前自己看，写完过一会儿再看。照样同步得了，两台一起写也不丢。</summary>
    /// <param name="how">0 建的时候会盖掉同名的，1 传完了才发现有人先写了也照收，2 拿旧的标记也删得掉。</param>
    [GitTheory, InlineData(true, 1), InlineData(true, 2), InlineData(false, 2), InlineData(true, 0), InlineData(false, 0)]
    public async Task 试出来靠不住的退回写前复核(bool isOne, int how)
    {
        var server = Cloud(isOne);
        var tests = 0;
        // 只在试本领的文件夹里装成靠不住，看它判得对不对。
        var line = new Meddler(server, (ask, reply) =>
        {
            if (reply.Status is not (409 or 412)) return reply;
            var isOdd = how switch
            {
                0 => FakeCloud.IsWrite(ask) && (isOne ? ask.Url.Query.Contains("conflictBehavior") : ask.Header("Dropbox-API-Arg")!.Contains("\"add\"")),
                1 => ask.Url.Host == "up.example",
                _ => FakeCloud.IsRemoval(ask),
            };
            if (!isOdd) return reply;
            tests++;
            if (how != 1) return new HttpReply(200, HttpAsk.Table(), "{}".Bytes());
            // 真的收下了，标记也跟着长。
            var path = server.Leftovers.Single(path => path.EndsWith("/a.md", StringComparison.Ordinal));
            server.Put(ask.Body!, path);
            return server.About(path);
        });
        using var ledger = Own(new Rig(server)).Ledger();
        var traits = await server.Over(line).Probe(isWriting: true, default);
        Assert.True(tests > 0);
        Assert.Equal((false, false, false, true, true), (traits.GuardsWrites, traits.GuardsRemoval, traits.GuardsNewMove, traits.CanMove, traits.TellsTag));
        Assert.Empty(server.Leftovers);

        var (one, two) = (Device(server), Device(server, "手机"));
        foreach (var device in (Rig[])[one, two])
        {
            using var books = device.Ledger();
            books.Belong(server.Over(server).Identity);
            books.Traits = traits;
        }
        for (var at = 0; at < 5; at++) one.Put($"{at}.md", Handy.Lines(at * 10, at * 10 + 6));
        await Fine(one);
        await Fine(two);
        var want = Stir(one);
        two.Put("0.md", Handy.Lines(0, 6) + "手机加的\n");
        var id = isOne ? server.IdOf("2.md") : "";
        await Task.WhenAll(Task.Run(() => one.Sync()), Task.Run(() => two.Sync()));
        for (var turn = 0; turn < 4; turn++)
        {
            foreach (var device in (Rig[])[one, two])
            {
                device.Clock.Pass(40);
                await Fine(device);
            }
        }
        want["0.md"] += "手机加的\n";
        Same(server, one, two);
        Handy.Same(want, server.All);
        // 换名字还是换名字，不是传一份新的再删旧的：分享出去的链接、以前的版本都跟着它。
        if (isOne) Assert.Equal(id, server.IdOf("二.md"));
    }
}

/// <summary>两家网盘，每家再配上各种搭配。</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class CloudsAndAttribute(params object[] each) : Xunit.Sdk.DataAttribute
{
    public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo test) => from isOne in (bool[])[true, false] from one in each select (object[])[isOne, one];
}
