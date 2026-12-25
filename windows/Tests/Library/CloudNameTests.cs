using System.Text.Json.Nodes;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>名字：网盘不收的、只差大小写的、说不清是什么的。还有大文件和散列。</summary>
public class CloudNameTests : CloudBench
{
    // 不收的

    [Theory]
    [InlineData("读书/a:b.md", "读书/a:b.md")]
    [InlineData(" 开头.md", "开头结尾不能是空格")]
    [InlineData("结尾 /茶.md", "开头结尾不能是空格")]
    [InlineData("con/茶.md", "留着自己用")]
    [InlineData("LPT3", "留着自己用")]
    [InlineData("~$表.docx", "留着自己用")]
    [InlineData("一_VTI_二.md", "留着自己用")]
    [InlineData("问号?.md", "不能有 ?")]
    public void 微软不收的名字(string path, string say) =>
        Assert.Contains(say == path ? "不能有 :" : say, OneDriveNames.Problem(path));

    [Fact]
    public void 微软收得下的别拦着()
    {
        foreach (var path in (string[])["茶.md", "读书/a & b # 100% c.md", "v1.0.0", "console.md", "com10", "a.lock", "𠮷.md", ".lock.md", "_vt_.md"]) Assert.Null(OneDriveNames.Problem(path));
        Assert.Null(OneDriveNames.Problem(new string('长', 255)));
        Assert.Contains("太长", OneDriveNames.Problem(new string('长', 256)));
        // 连来源自己的位置一起算。
        var deep = string.Join('/', Enumerable.Repeat(new string('深', 98), 4));
        Assert.Null(OneDriveNames.Problem(deep, "笔记"));
        Assert.Contains("400", OneDriveNames.Problem(deep, "很长的位置"));
    }

    /// <summary>forms 只有盘的最外面不让用。那里已经有这一夹的，是它自己收过的，往里放不拦。</summary>
    [GitFact]
    public async Task 最外面不能叫的名字()
    {
        var server = Cloud(isOne: true);
        var whole = new Origin.OneDrive("").Remote(server.Secret, server)!;
        Assert.Equal(TroubleCode.InvalidName, (await Assert.ThrowsAsync<Trouble>(() => ((IBrowsing)whole).MakeFolder("Forms", default))).Code);
        Assert.Equal(TroubleCode.InvalidName, whole.Objection("forms/茶.md", 6)?.Code);
        Assert.DoesNotContain(server.Requests, ask => ask.Method == "POST");
        Assert.Equal("Forms", (await ((IBrowsing)server.Over(server)).MakeFolder("Forms", default)).Name);
        using var ledger = new Ledger(Scratch().File("同步.sqlite"));
        ledger.SetThings([new Thing("F", null, "", Thing.Sort.Folder), new Thing("S", "F", "Forms", Thing.Sort.Folder)], [], "上次的");
        var there = new Origin.OneDrive("F").Remote("", server)!;
        there.Use(ledger, isWriting: true);
        Assert.Null(there.Objection("Forms/茶.md", 6));
        Assert.Null(there.Objection("forms/深/茶.md", 6));
    }

    /// <summary>不收的说出来，一个请求都不发；别的照传。改成了不收的名字，对面原来那份留着，改回来才跟着动。</summary>
    [GitTheory, Clouds]
    public async Task 不收的名字说出来别的照传(bool isOne)
    {
        var (server, one, two) = await Five(isOne);
        var odd = isOne ? "a:b.md" : "a\\b.md";
        Move(one, "0.md", odd);
        one.Put("新.md", "新的\n");
        for (var turn = 0; turn < 2; turn++)
        {
            var report = await one.Sync();
            Assert.Equal(["0.md", odd], report.Troubles.Keys.Order(StringComparer.Ordinal));
            Assert.Contains(odd, report.Troubles["0.md"]);
            Assert.Contains(isOne ? "不能有 :" : "不能有 \\", report.Troubles[odd]);
            Assert.Equal((6, Handy.Lines(0, 6)), (server.All.Count, server.All["0.md"]));
            Assert.DoesNotContain(server.Requests, ask => Names(server, ask, odd));
        }
        Move(one, odd, "好了.md");
        await Fine(one);
        await Fine(two);
        Same(server, one, two);
        Assert.Equal((6, true), (server.All.Count, server.All.ContainsKey("好了.md")));
    }

    /// <summary>有的名字它会建到别处去，还说建好了：说出来，不再一趟一趟地往别处堆。</summary>
    [GitFact]
    public async Task 建到别处去的不再试()
    {
        var (server, one, _) = await Five(isOne: true);
        var line = new Meddler(server, (ask, reply) => ask.Method == "PUT" && reply.Status == 201 && Names(server, ask, "v1.0.0")
            ? reply with { Body = reply.Body.Text().Replace("\"name\":\"v1.0.0\"", "\"name\":\"v2.0.0\"").Bytes() } : reply);
        one.Put("v1.0.0", "版本说明\n");
        using var ledger = one.Ledger();
        var engine = new Engine(one.Folder, server.Over(line), ledger, "书房") { Now = one.Clock.Now };
        // 头一次说存到别处去了。装成是列目录时也看不到它。
        server.Plan = ask => server.IsList(ask) ? new Fault.EmptyList() : null;
        for (var turn = 0; turn < 3; turn++) Assert.Contains("别处", (await engine.Run()).Troubles["v1.0.0"]);
        Assert.Equal(1, Count(server, FakeCloud.IsWrite));
        Assert.Equal("版本说明\n", one.Disk.Text("v1.0.0"));
    }

    /// <summary>写完、挪完、建完的回应里没说在哪里、是哪一版（文档里的例子就是这样）：照样算成，不当成存到了别处。</summary>
    [GitFact]
    public async Task 回应里说得少的照样算成()
    {
        var (server, one, two) = await Five(isOne: true);
        var line = new Meddler(server, (ask, reply) =>
        {
            if (server.IsList(ask) || ask.Method == "GET" || !reply.IsDone || reply.Body.Length == 0 || JsonNode.Parse(reply.Body) is not JsonObject item || item["id"] is null) return reply;
            foreach (var name in (string[])["parentReference", "eTag", "cTag"]) item.Remove(name);
            if (item["file"] is not null) item["file"] = new JsonObject();
            return reply with { Body = item.ToJsonString().Bytes() };
        });
        one.Put("深/里/新.md", "新的\n");
        one.Put("0.md", "改过了\n");
        Move(one, "1.md", "深/一.md");
        for (var turn = 0; turn < 2; turn++) Fine(await one.Sync(over: line));
        await Fine(two);
        Same(server, one, two);
        Assert.Equal(6, server.All.Count);
    }

    // 大小写

    /// <summary>只改大小写，文件和文件夹都试；每一步都轮流断一次，断在哪里都接得上，另一台也只是跟着改名。</summary>
    [GitTheory, CloudsAnd("茶/Tea.md", "酒/tea.md", "茶/新.md")]
    public async Task 只改大小写断在哪里都接得上(bool isOne, string goal)
    {
        foreach (var fault in (Fault[])[new Fault.ReplyLost(), new Fault.Lost()])
        {
            for (var broken = 0; ; broken++)
            {
                var server = Cloud(isOne);
                var (one, two) = (Device(server, isBlind: true), Device(server, "手机", isBlind: true));
                one.Put("茶/tea.md", Handy.Lines(1, 6));
                one.Put("茶/别的.md", "别的\n");
                await Fine(one);
                await Fine(two);
                one.Folder.Move("茶/tea.md", goal);
                // 只改大小写的，内容也改过照样认得出是它。
                if (broken % 2 == 1 && goal == "茶/Tea.md") one.Put(goal, Handy.Lines(1, 6) + "改名以后又写的\n");
                var (want, asked) = (one.Disk.All(), 0);
                server.Plan = _ => asked++ == broken ? fault : null;
                await one.TrySync();
                server.Plan = null;
                // 挪到一半的时候，另一台看见了也不当成删了。
                await two.TrySync();
                Assert.Empty(two.Folder.Trashed());
                Assert.Contains(Handy.Lines(1, 6), string.Concat(two.Disk.All().Values));
                for (var turn = 0; turn < 3; turn++) foreach (var device in (Rig[])[one, two]) await device.TrySync();
                await Fine(one);
                await Fine(two);
                Handy.Same(want, server.All);
                Same(server, one, two);
                Assert.Empty(two.Folder.Trashed());
                if (asked <= broken) break;
            }
        }
    }

    /// <summary>只改大小写没改成，新的又传不上去：对面原来那份一直在，不能先删了再说。</summary>
    [GitTheory, CloudsAnd(false, true)]
    public async Task 只改大小写没成的时候旧的还在(bool isOne, bool isEdited)
    {
        var server = Cloud(isOne);
        var one = Device(server, isBlind: true);
        one.Put("tea.md", Handy.Lines(1, 6));
        one.Put("别的.md", "别的\n");
        await Fine(one);
        one.Folder.Move("tea.md", "Tea.md");
        if (isEdited) one.Put("Tea.md", Handy.Lines(1, 6) + "又写的\n");
        server.Plan = ask => FakeCloud.IsMove(ask) || FakeCloud.IsWrite(ask) || ask.Url.AbsolutePath.EndsWith("/createUploadSession", StringComparison.Ordinal) ? new Fault.Status(500) : null;
        for (var turn = 0; turn < 3; turn++)
        {
            Assert.NotEmpty((await one.Sync()).Troubles);
            Assert.Equal(Handy.Lines(1, 6), server.All.GetValueOrDefault("tea.md"));
        }
        server.Plan = null;
        await Fine(one);
        Same(server, one);
        Assert.Equal(["Tea.md", "别的.md"], server.All.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>设备断在挪到一半再也没有回来：别的设备看见两次就替它挪完。</summary>
    [GitFact]
    public async Task 挪到一半的那台没了别的接着挪()
    {
        var server = Cloud(isOne: false);
        var (one, two) = (Device(server, isBlind: true), Device(server, "手机", isBlind: true));
        one.Put("tea.md", Handy.Lines(1, 6));
        one.Put("别的.md", "别的\n");
        await Fine(one);
        await Fine(two);
        one.Folder.Move("tea.md", "Tea.md");
        var moves = 0;
        server.Plan = ask => FakeCloud.IsMove(ask) && ++moves > 1 || moves > 1 ? new Fault.Lost() : null;
        await one.TrySync();
        server.Plan = null;
        Assert.Equal([".markio-case-Tea.md"], server.Leftovers);
        Assert.Equal(["tea.md"], (await two.Sync()).Untouched.Select(it => it.Path.ToLowerInvariant()));
        Assert.Equal(2, two.Disk.All().Count);
        await Fine(two);
        Same(server, two);
        Assert.Equal(["Tea.md", "别的.md"], two.Disk.All().Keys.Order(StringComparer.Ordinal));
        await Fine(one);
        Same(server, one, two);
    }

    /// <summary>分得清大小写的设备上有两个只差大小写的：网盘放不下，说出来，两份都不丢，也不来回改。</summary>
    [GitTheory, Clouds]
    public async Task 两个只差大小写的放不下说出来(bool isOne)
    {
        var (server, one, two) = await Five(isOne);
        one.Put("Tea.md", "大写的\n");
        one.Put("tea.md", "小写的\n");
        for (var turn = 0; turn < 2; turn++)
        {
            var report = await one.Sync();
            Assert.Contains("只差大小写", Assert.Single(report.Troubles).Value);
        }
        await Fine(two);
        Handy.Same(server.All, two.Disk.All());
        Assert.Equal((6, "大写的\n", "小写的\n"), (server.All.Count, one.Disk.Text("Tea.md"), one.Disk.Text("tea.md")));
    }

    /// <summary>对面的文件夹改了大小写，这边跟着它的写，不当成少了一夹、多了一夹。</summary>
    [GitFact]
    public async Task 对面给文件夹改了大小写()
    {
        var server = Cloud(isOne: true);
        var one = Device(server, isBlind: true);
        for (var at = 0; at < 6; at++) one.Put($"notes/{at}.md", $"第 {at} 篇\n");
        await Fine(one);
        server.Move("notes", "Notes");
        one.Put("notes/1.md", "改过了\n");
        one.Put("notes/新.md", "新的\n");
        await Fine(one);
        await Fine(one);
        Assert.Equal(7, server.All.Count);
        Assert.Equal(("改过了\n", "新的\n"), (server.All["Notes/1.md"], server.All["Notes/新.md"]));
        Assert.Equal((7, 0), (one.Disk.All().Count, one.Folder.Trashed().Count));
    }

    // 说不清的

    /// <summary>别人共享进来的快捷方式、在线文档：留着不动，说得出是哪几个；本地正好有同名的，不往里传也不删。</summary>
    [GitTheory, Clouds]
    public async Task 说不清的不动也不当成没有(bool isOne)
    {
        var (server, one, _) = await Five(isOne);
        var line = new Meddler(server, (ask, reply) =>
        {
            if (!server.IsList(ask)) return reply;
            var page = JsonNode.Parse(reply.Body)!;
            JsonNode odd = isOne ? new JsonObject { ["id"] = "Z!1", ["name"] = "共享", ["remoteItem"] = new JsonObject { ["id"] = "z" }, ["parentReference"] = new JsonObject { ["id"] = server.Folder } }
                : new JsonObject { [".tag"] = "file", ["name"] = "共享", ["path_lower"] = "/笔记/共享", ["path_display"] = "/笔记/共享", ["rev"] = "1", ["size"] = 3, ["is_downloadable"] = false };
            page[isOne ? "value" : "entries"]!.AsArray().Add(odd);
            return reply with { Body = page.ToJsonString().Bytes() };
        });
        one.Put("共享/一.md", "本地的\n");
        one.Put("0.md", "改过了\n");
        var before = server.Requests.Count;
        for (var turn = 0; turn < 2; turn++)
        {
            var report = await one.Sync(over: line);
            Assert.Equal(("共享", true), (Assert.Single(report.Untouched).Path, report.Untouched[0].Why.Contains("没有动它")));
            Assert.Equal(["共享/一.md"], report.Troubles.Keys);
        }
        Assert.DoesNotContain(server.Requests.Skip(before), ask => Names(server, ask, "一.md"));
        Assert.Equal(("本地的\n", "改过了\n", 5), (one.Disk.Text("共享/一.md"), server.All["0.md"], server.All.Count));
    }

    /// <summary>个人的盘，同一个编号有时换一种大小写、少一个开头的零：还是那一个，不能当成搬走了。</summary>
    [GitFact]
    public async Task 编号换了写法还是那一个()
    {
        var server = Cloud(isOne: true);
        var turns = 0;
        // 上一层的编号一次大写一次小写。
        var line = new Meddler(server, (ask, reply) => ask.Url.Host != "graph.microsoft.com" || reply.Body.Length == 0 ? reply
            : reply with { Body = System.Text.RegularExpressions.Regex.Replace(reply.Body.Text(), "(\"parentReference\":\\{\"id\":\")([^\"]+)", match => match.Groups[1].Value + (++turns % 2 == 0 ? "0" : "") + match.Groups[2].Value.ToLowerInvariant()).Bytes() });
        var (one, two) = (Device(server), Device(server, "手机"));
        for (var at = 0; at < 8; at++) one.Put($"夹/{at}.md", $"第 {at} 篇\n");
        foreach (var device in (Rig[])[one, two, one]) Fine(await device.Sync(over: line));
        two.Put("夹/3.md", "手机改的\n");
        Move(two, "夹/4.md", "别的夹/四.md");
        File.Delete(two.Disk.File("夹/5.md"));
        foreach (var device in (Rig[])[two, one, two]) Fine(await device.Sync(over: line));
        Same(server, one, two);
        Assert.Equal((7, 1), (server.All.Count, one.Folder.Trashed().Count));
    }

    // 内容

    /// <summary>取来的少了一截、换成了登录页，又没有长度可比：靠大小和散列看得出来，不落到本地。</summary>
    [GitTheory, CloudsAnd(0, 1, 2)]
    public async Task 取来的对不上不落到本地(bool isOne, int how)
    {
        var (server, one, two) = await Five(isOne);
        two.Put("0.md", Handy.Lines(0, 40));
        await Fine(two);
        var here = one.Disk.All();
        var line = new Meddler(server, (ask, reply) => !FakeCloud.IsRead(ask) ? reply : reply with
        {
            Headers = reply.Headers.Where(one => !one.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)).ToDictionary(StringComparer.OrdinalIgnoreCase),
            Body = how switch { 0 => reply.Body[..(reply.Body.Length / 2)], 1 => "<html>请登录</html>".Bytes(), _ => [] },
        });
        Assert.Contains("没有收全", (await one.Sync(over: line)).Troubles["0.md"]);
        Handy.Same(here, one.Disk.All());
        await Fine(one);
        Same(server, one, two);
    }

    /// <summary>公司的盘会往 Office 文件里添东西，说的大小、散列就和真的对不上：取两次一样就是它，不能永远取不下来。</summary>
    [GitFact]
    public async Task 对面自己说的不准的附件也取得下来()
    {
        var (server, one, _) = await Five(isOne: true);
        server.Put(Noise(3_000), "表.xlsx");
        var line = new Meddler(server, (ask, reply) => ask.Url.Host != "graph.microsoft.com" ? reply
            : reply with { Body = reply.Body.Text().Replace("\"size\":3000", "\"size\":2990").Replace(QuickXor.Of(Noise(3_000)), QuickXor.Of([1])).Bytes() });
        Fine(await one.Sync(over: line));
        Assert.Equal(Noise(3_000), File.ReadAllBytes(one.Disk.File("表.xlsx")));
        server.ForgetRequests();
        Fine(await one.Sync(over: line));
        Assert.Equal(0, Count(server, FakeCloud.IsRead));
    }

    /// <summary>大的一片一片传，哪一片断了都从断的地方接着，不从头来；最后那一片的回音丢了也认得出是自己传的。</summary>
    [GitTheory, CloudsAnd(false, true)]
    public async Task 大文件断在哪一片都接得上(bool isOne, bool isLost)
    {
        var size = isOne ? 3 * OneDrive.Slice - 1_000 : Dropbox.Large + 3_000_000;
        var data = Noise(size);
        var whole = 0L;
        for (var broken = 0; ; broken++)
        {
            var server = Cloud(isOne);
            var one = Device(server);
            await Fine(one);
            one.Disk.Put(data, "录音.m4a");
            var (at, carried) = (0, 0L);
            server.Plan = ask =>
            {
                if (!FakeCloud.IsWrite(ask)) return null;
                carried += ask.Body!.Length;
                return at++ == broken ? isLost ? new Fault.ReplyLost() : new Fault.Lost() : null;
            };
            await one.Sync();
            var isOver = at <= broken;
            if (broken == 0) whole = size;
            server.Plan = null;
            await Fine(one);
            Assert.Equal([("录音.m4a", ContentHash.Of(data))], server.Files.Select(file => (file.Key, ContentHash.Of(file.Value))));
            Assert.Equal(size, new FileInfo(one.Disk.File("录音.m4a")).Length);
            // 最多白传一片。
            Assert.True(carried <= whole + Math.Max(OneDrive.Slice, Dropbox.Slice), $"第 {broken} 片断了，一共传了 {carried} 个字节");
            if (isOver) return;
        }
    }

    // 散列

    /// <summary>照公开的算法一位一位地算，和快的那一种对一遍；一个字节的那一条是别家（rclone）测试里写着的。</summary>
    [Fact]
    public void 微软的散列()
    {
        Assert.Equal("AAAAAAAAAAAAAAAAAAAAAAAAAAA=", QuickXor.Of([]));
        Assert.Equal("SgAAAAAAAAAAAAAAAQAAAAAAAAA=", QuickXor.Of([0x4a]));
        for (var size = 1; size < 700; size += size < 340 ? 1 : 37)
        {
            var data = Noise(size, size);
            Assert.Equal(Slow(data), QuickXor.Of(data));
        }
        // 隔着 160 个字节对调两处，看不出来。
        var one = Noise(400);
        var other = one.ToArray();
        (other[3], other[163]) = (one[163], one[3]);
        Assert.NotEqual(one[3], one[163]);
        Assert.Equal(QuickXor.Of(one), QuickXor.Of(other));

        static string Slow(byte[] data)
        {
            var bits = new bool[160];
            for (var at = 0; at < data.Length; at++) for (var bit = 0; bit < 8; bit++) bits[(at * 11 + bit) % 160] ^= (data[at] >> bit & 1) == 1;
            for (var bit = 0; bit < 64; bit++) bits[96 + bit] ^= ((long)data.Length >> bit & 1) == 1;
            var hash = new byte[20];
            for (var bit = 0; bit < 160; bit++) if (bits[bit]) hash[bit / 8] |= (byte)(1 << bit % 8);
            return Convert.ToBase64String(hash);
        }
    }

    /// <summary>隔着几行对调的两篇，OneDrive 说散列一样：不能信，要取来看。</summary>
    [GitFact]
    public async Task 对调了几行的不当成一样()
    {
        var server = Cloud(isOne: true);
        var (one, two) = (Device(server), Device(server, "手机"));
        // 每行正好 160 个字节。
        string Line(char word) => new string(word, 159) + "\n";
        one.Put("茶.md", Line('a') + Line('b') + Line('c'));
        two.Put("茶.md", Line('c') + Line('b') + Line('a'));
        Assert.Equal(QuickXor.Of(one.Disk.Text("茶.md")!.Bytes()), QuickXor.Of(two.Disk.Text("茶.md")!.Bytes()));
        await Fine(one);
        await two.Sync();
        for (var turn = 0; turn < 2; turn++) foreach (var device in (Rig[])[one, two]) await Fine(device);
        Same(server, one, two);
        var all = string.Concat(server.All.Values);
        Assert.Contains(Line('a') + Line('b') + Line('c'), all);
        Assert.Contains(Line('c') + Line('b') + Line('a'), all);
    }

    [Fact]
    public void Dropbox的散列()
    {
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData([])), ContentHash.Of([]));
        var data = Noise((4 << 20) + 10);
        byte[] both = [.. System.Security.Cryptography.SHA256.HashData(data.AsSpan(0, 4 << 20)), .. System.Security.Cryptography.SHA256.HashData(data.AsSpan(4 << 20))];
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(both)), ContentHash.Of(data));
    }
}
