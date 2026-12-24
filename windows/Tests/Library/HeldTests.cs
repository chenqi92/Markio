using Xunit;

namespace Markio.Tests.Library;

/// <summary>WebDAV 和 S3 上的两条老毛病：问了没答就当成答了；挪过去的没传上去，原来那份却先删了。</summary>
public class HeldTests : LibraryBench
{
    private async Task<(ILooseServer Server, Rig One)> Five(int kind)
    {
        var server = Either(kind);
        var one = Rig(server);
        for (var at = 0; at < 5; at++) one.Put($"{at}.md", Handy.Lines(at * 10, at * 10 + 6));
        Assert.Empty((await one.Sync()).Troubles);
        // 刚写的过一会儿才算有把握。
        one.Clock.Pass(60);
        await one.Sync();
        return (server, one);
    }

    private static void Answer(Rig device, IReadOnlyList<string> held, bool isGone)
    {
        using var ledger = device.Ledger();
        var engine = new Engine(device.Folder, device.Server.Over(device.Server), ledger, "书房");
        if (isGone) engine.Approve(held);
        else engine.PutBack(held);
    }

    // 问了还没答

    /// <summary>中间改过一篇、别人补回来一篇，都不算答过：那几篇一直不动。</summary>
    [Theory, CombinatorialData(2, 2, 2)]
    public async Task 对面全没了问到人答为止(int kind, int restores, int isGone)
    {
        var (server, one) = await Five(kind);
        foreach (var path in server.All.Keys.ToList()) server.Delete(path);
        var here = one.Disk.All();
        Assert.Equal(5, (await one.Sync()).Held.Count);
        one.Put("0.md", here["0.md"] = "问着的时候改了一篇\n");
        if (restores == 1) server.Put(here["1.md"], "1.md");
        string[] want = restores == 1 ? ["0.md", "2.md", "3.md", "4.md"] : ["0.md", "1.md", "2.md", "3.md", "4.md"];
        for (var turn = 0; turn < 3; turn++)
        {
            Assert.Equal(want, (await one.Sync()).Held);
            Handy.Same(here, one.Disk.All());
            Assert.Empty(one.Folder.Trashed());
            // 改过的也先不往对面放。
            Assert.Equal(restores, server.All.Count);
        }
        // 问着的时候新写的不受牵连。
        one.Put("新的.md", here["新的.md"] = "新的\n");
        var report = await one.Sync();
        Assert.Equal((want.Length, "新的\n"), (report.Held.Count, server.All["新的.md"]));

        Answer(one, report.Held, isGone == 1);
        await one.Sync();
        Assert.Empty((await one.Sync()).Held);
        // 说是真删的：没改过的进回收站，改过的留下来传上去。
        if (isGone == 1) foreach (var path in want.Skip(1)) here.Remove(path);
        Handy.Same(here, one.Disk.All());
        Handy.Same(here, server.All);
        Assert.Equal(isGone == 1 ? want.Length - 1 : 0, one.Folder.Trashed().Count);
    }

    /// <summary>反过来，本地一下全没了：又写了一篇同名的、又放回来一篇，别的还是要问。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 本地全没了问到人答为止(int kind)
    {
        var (server, one) = await Five(kind);
        var there = server.All.ToDictionary(Paths.It);
        foreach (var path in there.Keys) File.Delete(one.Disk.File(path));
        Assert.Equal(5, (await one.Sync()).Held.Count);
        one.Put("0.md", there["0.md"]);
        for (var turn = 0; turn < 2; turn++)
        {
            Assert.Equal(["1.md", "2.md", "3.md", "4.md"], (await one.Sync()).Held);
            Handy.Same(there, server.All);
        }
        Answer(one, ["1.md", "2.md", "3.md", "4.md"], isGone: false);
        Assert.Empty((await one.Sync()).Held);
        Handy.Same(there, one.Disk.All());
    }

    /// <summary>都放回来了，就没什么可问的。</summary>
    [Fact]
    public async Task 都放回来了就不问了()
    {
        var (server, one) = await Five(0);
        var here = one.Disk.All();
        foreach (var path in here.Keys) server.Delete(path);
        await one.Sync();
        foreach (var (path, text) in here) server.Put(text, path);
        Assert.Empty((await one.Sync()).Held);
        // 以后再少一两篇，照平常的删。
        server.Delete("0.md");
        Assert.Empty((await one.Sync()).Held);
        Assert.Equal(4, one.Disk.All().Count);
    }

    /// <summary>对面删了、我改过，重新传的时候没传成，对面又放回来了：照原来说好的合，不能一句写两遍。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 重新传没传成对面又放回来了(int kind)
    {
        var (server, one) = await Five(kind);
        var text = Handy.Lines(0, 6);
        var mine = text.Replace("第〔3〕段", "第〔3〕段，书房改过");
        server.Delete("0.md");
        one.Put("0.md", mine);
        server.Plan = ask => ask.Method == "PUT" ? new Fault.Status(500) : null;
        Assert.Contains("0.md", (await one.Sync()).Troubles.Keys);
        server.Plan = null;
        server.Put(text.Replace("第〔5〕段", "第〔5〕段，别处改过"), "0.md");
        await one.Sync();
        await one.Sync();
        Assert.Equal(mine.Replace("第〔5〕段", "第〔5〕段，别处改过"), one.Disk.Text("0.md"));
        Handy.Same(one.Disk.All(), server.All);
    }

    private static bool Lists(HttpAsk ask, string folder) => ask.Method == "PROPFIND" && ask.Url.AbsoluteUri.TrimEnd('/').EndsWith(Percent.Encode(folder), StringComparison.Ordinal);

    /// <summary>问着的时候，那一夹有一趟没看清楚：不算答过，还问着，一篇都不动。</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task 有一趟没看清楚的不算答过(bool isThere)
    {
        // 读不出来的文件夹，Windows 上没有这么简单的办法装出来。
        if (!isThere && OperatingSystem.IsWindows()) return;
        var server = new FakeDav();
        var one = Rig(server);
        for (var at = 0; at < 14; at++) one.Put($"{at:00}.md", $"第 {at} 篇\n");
        string[] six = [.. Enumerable.Range(0, 6).Select(at => $"归档/{at}.md")];
        foreach (var path in six) one.Put(path, $"{path} 的字\n");
        one.Put("归档/深/底.md", "底\n");
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();
        foreach (var path in six)
        {
            if (isThere) server.Delete(path);
            else File.Delete(one.Disk.File(path));
        }
        Assert.Equal(six, (await one.Sync()).Held);
        // 这一趟偏偏那一夹看不了。
        if (isThere) server.Plan = ask => Lists(ask, "归档") ? new Fault.Status(500) : null;
        else File.SetUnixFileMode(one.Disk.File("归档"), UnixFileMode.None);
        try
        {
            for (var turn = 0; turn < 2; turn++) Assert.Equal(six, (await one.Sync()).Held);
        }
        finally
        {
            if (!isThere) File.SetUnixFileMode(one.Disk.File("归档"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        server.Plan = null;
        // 放回来两篇，剩下的不到五篇了，也还问着。
        foreach (var path in six[..2])
        {
            if (isThere) server.Put($"{path} 的字\n", path);
            else one.Put(path, $"{path} 的字\n");
        }
        var report = await one.Sync();
        Assert.Equal(six[2..], report.Held);
        Assert.Equal((21, 21, 0), (one.Disk.All().Count + (isThere ? 0 : 4), server.All.Count + (isThere ? 4 : 0), one.Folder.Trashed().Count));
        Answer(one, report.Held, isGone: true);
        await one.Sync();
        Assert.Empty((await one.Sync()).Held);
        Assert.Equal(17, server.All.Count);
        Handy.Same(server.All, one.Disk.All());
    }

    // 挪过去的没传上去

    /// <summary>挪过去的那一夹在对面看不了：新的没传成，原来那份就不能删。看得了以后才跟着挪。</summary>
    /// <param name="how">0 原样挪，1 改了几句，2 应用里挪的，名字、字都换了。</param>
    [Theory, CombinatorialData(2, 3)]
    public async Task 挪进看不了的文件夹里原来那份不能删(int which, int how)
    {
        var server = new FakeDav();
        var one = Rig(server);
        for (var at = 0; at < 5; at++) one.Put($"{at}.md", Handy.Lines(at * 10, at * 10 + 6));
        one.Put("归档/旧的.md", "早就在这里\n");
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();
        var (text, now) = (server.All["0.md"], how == 2 ? "归档/丙.md" : "归档/0.md");
        Move(one, "0.md", now);
        if (how == 1) one.Put(now, "写在前面\n\n" + text);
        if (how == 2)
        {
            one.Put(now, "整篇重新写过\n");
            using var ledger = one.Ledger();
            ledger.Move([("0.md", now)]);
        }
        server.Plan = ask => Lists(ask, "归档") ? new Fault.Status(which == 0 ? 403 : 500) : null;
        for (var turn = 0; turn < 3; turn++)
        {
            var report = await one.Sync();
            Assert.Equal(text, server.All.GetValueOrDefault("0.md"));
            Assert.Contains(now, report.Troubles.Keys);
            Assert.Contains(now, report.Troubles.GetValueOrDefault("0.md"));
        }
        server.Plan = null;
        for (var turn = 0; turn < 2; turn++) await one.Sync();
        Assert.Empty((await one.Sync()).Troubles);
        Assert.DoesNotContain("0.md", server.All.Keys);
        Handy.Same(one.Disk.All(), server.All);
    }

    /// <summary>应用里挪进去以后，本地那一夹读不出来了：不知道新的那份还在不在，原来那份先留着。</summary>
    [Fact]
    public async Task 挪进去以后本地那一夹读不出来也不删()
    {
        if (OperatingSystem.IsWindows()) return;
        var (server, one) = await Five(0);
        Move(one, "0.md", "私/0.md");
        using (var ledger = one.Ledger()) ledger.Move([("0.md", "私/0.md")]);
        File.SetUnixFileMode(one.Disk.File("私"), UnixFileMode.None);
        try
        {
            await one.Sync();
            Assert.Contains("0.md", server.All.Keys);
        }
        finally
        {
            File.SetUnixFileMode(one.Disk.File("私"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        await one.Sync();
        await one.Sync();
        Assert.Equal((5, true), (server.All.Count, server.All.ContainsKey("私/0.md")));
    }

    /// <summary>换了名字、这会儿正被别的程序占着读不出来的附件：一样大的就当成是它，读得出来以前原来那份不删。</summary>
    [Fact]
    public async Task 换了名字又读不出来的原来那份不能删()
    {
        if (OperatingSystem.IsWindows()) return;
        var (server, one) = await Five(0);
        one.Put("图/一.bin", "图里的东西\0一二三");
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();
        Move(one, "图/一.bin", "图/二.bin");
        File.SetUnixFileMode(one.Disk.File("图/二.bin"), UnixFileMode.None);
        for (var turn = 0; turn < 2; turn++)
        {
            Assert.Contains("图/二.bin", (await one.Sync()).Troubles.GetValueOrDefault("图/一.bin"));
            Assert.Contains("图/一.bin", server.All.Keys);
        }
        File.SetUnixFileMode(one.Disk.File("图/二.bin"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await one.Sync();
        await one.Sync();
        Handy.Same(one.Disk.All(), server.All);
        Assert.DoesNotContain("图/一.bin", server.All.Keys);
    }

    /// <summary>挪过去盖掉了原来就有的一篇，也是挪：新的没传成，原来那份不能先删。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 挪过去盖掉别的一篇没传成也不能删(int kind)
    {
        var (server, one) = await Five(kind);
        var text = server.All["0.md"];
        File.Delete(one.Disk.File("1.md"));
        Move(one, "0.md", "1.md");
        server.Plan = ask => Writes(ask, "1.md") ? new Fault.Status(500) : null;
        for (var turn = 0; turn < 2; turn++)
        {
            Assert.Contains("1.md", (await one.Sync()).Troubles.GetValueOrDefault("0.md"));
            Assert.Equal(text, server.All.GetValueOrDefault("0.md"));
        }
        server.Plan = null;
        await one.Sync();
        await one.Sync();
        Assert.Equal((4, text), (server.All.Count, server.All["1.md"]));
        Handy.Same(one.Disk.All(), server.All);
    }

    private static void Move(Rig device, string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(device.Disk.File(to))!);
        File.Move(device.Disk.File(from), device.Disk.File(to));
    }

    private static bool Writes(HttpAsk ask, string name) => ask.Method is "PUT" or "MOVE" && $"{ask.Header("Destination")} {ask.Url.AbsoluteUri}".Contains(Percent.Encode(name), StringComparison.Ordinal);

    /// <summary>新的那份传不上去，对面原来那份就一直留着；传上去了才删。</summary>
    /// <param name="how">挪的时候改没改：一字没改、改了几句、连名字也换了、换了名字又几乎重写。</param>
    [Theory, CombinatorialData(2, 4, 3)]
    public async Task 挪过去没传成原来那份不能删(int kind, int how, int which)
    {
        var (server, one) = await Five(kind);
        var (old, text) = ("0.md", server.All["0.md"]);
        var now = how < 2 ? "新夹/0.md" : "新夹/换了名字.md";
        Move(one, old, now);
        if (how > 0) one.Put(now, "写在前面\n\n" + text);
        // 草稿先写在旁边的，也写在新夹里。
        server.Plan = ask => Writes(ask, "新夹") ? which switch { 0 => new Fault.Status(403), 1 => new Fault.Status(413), _ => new Fault.Status(500) } : null;
        for (var turn = 0; turn < 3; turn++)
        {
            var report = await one.Sync();
            Assert.Equal(text, server.All.GetValueOrDefault(old));
            Assert.DoesNotContain(now, server.All.Keys);
            Assert.Contains(now, report.Troubles.Keys);
            Assert.Contains(now, report.Troubles.GetValueOrDefault(old));
            // 先认出来了，后来几乎重写过，也还是它。
            if (how == 3) one.Put(now, $"完全换了一篇 {turn}\n");
        }
        server.Plan = null;
        var words = one.Disk.Text(now)!;
        using (var ledger = one.Ledger()) Engine.Forgive(ledger);
        await one.Sync();
        await one.Sync();
        Assert.Equal((false, words), (server.All.ContainsKey(old), server.All[now]));
        Assert.Empty((await one.Sync()).Troubles);
        Handy.Same(one.Disk.All(), server.All);
    }

    /// <summary>只改大小写也是搬：新名字没传成，旧的那一份也不能先删掉。</summary>
    [Theory, CombinatorialData(2, 2)]
    public async Task 只改大小写没传成原来那份也不能删(int kind, int isEdited)
    {
        var (server, one) = await Five(kind);
        one.Put("tea.md", "春茶，一两\n\n黄酒，二两\n");
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();
        var text = server.All["tea.md"];
        Move(one, "tea.md", "Tea.md");
        if (isEdited == 1) one.Put("Tea.md", text + "又写了一句\n");
        server.Plan = ask => Writes(ask, "Tea.md") ? new Fault.Status(500) : null;
        for (var turn = 0; turn < 3; turn++)
        {
            Assert.NotEmpty((await one.Sync()).Troubles);
            Assert.Equal(text, server.All.GetValueOrDefault("tea.md"));
        }
        server.Plan = null;
        await one.Sync();
        await one.Sync();
        Handy.Same(one.Disk.All(), server.All);
        Assert.DoesNotContain("tea.md", server.All.Keys);
    }

    /// <summary>没传成的那份人不要了，才是真的删。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 没传成的那份也删了才真的删(int kind)
    {
        var (server, one) = await Five(kind);
        Move(one, "0.md", "新夹/0.md");
        server.Plan = ask => Writes(ask, "新夹") ? new Fault.Status(403) : null;
        await one.Sync();
        Assert.Contains("0.md", server.All.Keys);
        File.Delete(one.Disk.File("新夹/0.md"));
        Assert.Empty((await one.Sync()).Troubles);
        Assert.DoesNotContain("0.md", server.All.Keys);
    }

    /// <summary>别的一篇传不上去，和删掉的这篇没有关系：该删就删。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 不相干的传不上去不耽误删(int kind)
    {
        var (server, one) = await Five(kind);
        server.Plan = ask => Writes(ask, "传不上") ? new Fault.Status(403) : null;
        one.Put("传不上.md", "完全是另一篇\n");
        File.Delete(one.Disk.File("0.md"));
        var report = await one.Sync();
        Assert.Equal(["传不上.md"], report.Troubles.Keys);
        Assert.DoesNotContain("0.md", server.All.Keys);
    }

    /// <summary>应用里挪的，里面的链接会跟着改，名字也可以换：靠记下的那一笔认出来。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 应用里挪的没传成原来那份也留着(int kind)
    {
        var server = Either(kind);
        server.Put("[乙](乙.md)\n", "甲.md");
        server.Put("乙\n", "乙.md");
        var library = Library(Scratch(), transport: server);
        Origin origin = kind == 0 ? new Origin.WebDav(FakeDav.Address, "小陈") : new Origin.S3(FakeS3.Endpoint, "cn-north-1", FakeS3.Bucket, ((FakeS3)server).Prefix, "AKIDEXAMPLE");
        var place = (await library.AddRemote("家里", origin, kind == 0 ? "密码" : ((FakeS3)server).Secret)).Id;
        await library.Refresh(place);
        server.Plan = ask => Writes(ask, "深") ? new Fault.Status(403) : null;
        var card = (await library.Docs()).Single(one => one.Path == "甲.md");
        await library.Move(card.Id, "深/丙.md");
        for (var turn = 0; turn < 2; turn++)
        {
            await library.Refresh(place);
            Assert.Equal("[乙](乙.md)\n", server.All.GetValueOrDefault("甲.md"));
            Assert.NotNull((await library.Status(place)).Trouble);
        }
        server.Plan = null;
        await library.Refresh(place);
        await library.Refresh(place);
        Assert.Equal(["乙.md", "深/丙.md"], server.All.Keys.Order(Paths.Sorting));
        Assert.Null((await library.Status(place)).Trouble);
    }

    /// <summary>服务器嫌太大的，记住这一份：内容没变、人没点，就不一遍一遍地传。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 太大的不每一趟都传(int kind)
    {
        var (server, one) = await Five(kind);
        var sent = 0;
        server.Plan = ask =>
        {
            if (ask.Method != "PUT" || ask.Body?.Text().StartsWith("很大") != true) return null;
            sent++;
            return new Fault.Status(413);
        };
        one.Put("大.bin", "很大的图\0");
        for (var turn = 0; turn < 3; turn++) Assert.Contains("太大", (await one.Sync()).Troubles["大.bin"]);
        Assert.Equal(1, sent);
        one.Put("大.bin", "很大的图，换了一张\0");
        await one.Sync();
        Assert.Equal(2, sent);
        using (var ledger = one.Ledger()) Engine.Forgive(ledger);
        await one.Sync();
        Assert.Equal(3, sent);
    }

    // 写好了没核实成

    /// <summary>写过去了、回头核实的那一下断了，要盯一阵；这一阵里我自己又换掉那一行，不能当成是别人盖掉了我的：换掉的不能又回来。</summary>
    [Fact]
    public async Task 盯着的时候自己又换掉的不会回来()
    {
        var server = new FakeDav();
        var one = Rig(server);
        one.Put("茶.md", "第一行\n第二行\n第三行\n第四行\n");
        one.Put("别的.md", "别的\n");
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();
        var isMoved = false;
        server.Plan = ask =>
        {
            if (ask.Method == "MOVE") isMoved = true;
            if (!isMoved || ask.Method != "PROPFIND") return null;
            isMoved = false;
            return new Fault.Lost();
        };
        foreach (var line in (string[])["买两盒茶", "买三盒茶"])
        {
            one.Put("茶.md", $"第一行\n{line}\n第二行\n第三行\n第四行\n");
            await one.Sync();
            one.Clock.Pass(3);
        }
        server.Plan = null;
        Assert.Equal("第一行\n买三盒茶\n第二行\n第三行\n第四行\n", server.All["茶.md"]);
        // 别处接着写了一句，我又把那一行换了。
        server.Put(server.All["茶.md"].Replace("第三行\n", "第三行\n别处写的一句\n"), "茶.md");
        one.Put("茶.md", "第一行\n买四盒茶\n第二行\n第三行\n第四行\n");
        for (var turn = 0; turn < 3; turn++)
        {
            await one.Sync();
            one.Clock.Pass(40);
        }
        const string want = "第一行\n买四盒茶\n第二行\n第三行\n别处写的一句\n第四行\n";
        Assert.Equal((want, want), (one.Disk.Text("茶.md"), server.All["茶.md"]));
    }

    // 对面满了

    /// <summary>对面放不下的大文件：腾出地方，下一趟就传得上去；一直满着的隔得越来越久才再试一次，小的照传；人点了马上试。</summary>
    [Theory, InlineData(0), InlineData(1)]
    public async Task 放不下的大文件隔得越来越久再试(int kind)
    {
        var (server, one) = await Five(kind);
        using var ledger = one.Ledger();
        long now = 1;
        var engine = new Engine(one.Folder, server.Over(server), ledger, "书房") { Now = one.Clock.Now, Width = 1, Ticks = () => now };
        void Pass(double minutes) => now += (long)(minutes * 60 * System.Diagnostics.Stopwatch.Frequency);
        var (sent, isFull) = (0, true);
        server.Plan = ask =>
        {
            if (ask.Method != "PUT" || ask.Body!.Length < 1 << 20) return null;
            sent++;
            return isFull ? new Fault.Status(507) : null;
        };
        one.Disk.Put(new byte[2 << 20], "照片.jpg");
        one.Disk.Put(new byte[3 << 20], "照片二.jpg");
        Assert.Equal(["照片.jpg", "照片二.jpg"], (await engine.Run()).Troubles.Keys.Order(Paths.Sorting));
        // 同一趟里，更大的不用再试。
        Assert.InRange(sent, 1, 2);
        // 马上腾出了地方，不用等。
        isFull = false;
        Assert.Empty((await engine.Run()).Troubles);
        Assert.Contains("照片二.jpg", server.All.Keys);

        (isFull, sent) = (true, 0);
        one.Disk.Put(new byte[4 << 20], "照片三.jpg");
        for (var turn = 0; turn < 6; turn++)
        {
            one.Put($"小{turn}.md", $"小的 {turn}\n");
            Assert.Contains("没有空间", (await engine.Run()).Troubles["照片三.jpg"]);
            Assert.Contains($"小{turn}.md", server.All.Keys);
            Pass(0.3);
        }
        Assert.Equal(2, sent);
        // 越隔越久，最多一刻钟。
        var tries = new List<int>();
        for (var minute = 0; minute < 60; minute++)
        {
            var before = sent;
            Pass(1);
            await engine.Run();
            if (sent > before) tries.Add(minute);
        }
        Assert.InRange(tries.Count, 4, 8);
        Assert.True(tries[^1] - tries[^2] is >= 14 and <= 17, string.Join(' ', tries));
        engine.Retry();
        isFull = false;
        Assert.Empty((await engine.Run()).Troubles);
        Assert.Contains("照片三.jpg", server.All.Keys);
    }

    // 快慢

    /// <summary>传不上去的一大堆、等着删的一大堆，不能一对一对地去读：每一篇一趟里最多读一次。</summary>
    [Fact]
    public async Task 传不上去的和要删的都很多也不慢()
    {
        var server = new FakeDav();
        var one = Rig(server);
        for (var at = 0; at < 200; at++) one.Put($"旧/{at}.md", Handy.Lines(at * 10, at * 10 + 20));
        await one.Sync();
        one.Clock.Pass(60);
        await one.Sync();
        for (var at = 0; at < 200; at++) File.Delete(one.Disk.File($"旧/{at}.md"));
        for (var at = 0; at < 300; at++) one.Put($"新/{at}.md", Handy.Lines(5_000 + at * 10, 5_000 + at * 10 + 20));
        server.Plan = ask => ask.Method == "PUT" ? new Fault.Status(507) : null;
        await one.Sync();
        // 机器忙的时候说不准，跑三趟看最快的一趟。
        var best = TimeSpan.MaxValue;
        for (var turn = 0; turn < 3; turn++)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var report = await one.Sync();
            best = clock.Elapsed < best ? clock.Elapsed : best;
            Assert.Equal((200, 300), (report.Held.Count, report.Troubles.Count));
        }
        Assert.True(best < TimeSpan.FromSeconds(2.5), $"最快的一趟也用了 {best.TotalMilliseconds} 毫秒");
    }
}
