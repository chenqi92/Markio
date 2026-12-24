using System.Diagnostics;
using System.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>多、大、深：一次传多少、传不过去怎么办、别让几个坏文件拖住别的。</summary>
public class GitSizeTests : GitBench
{
    // 推

    /// <summary>有两个文件不管怎么传都太大：记住它们，别的照推，也别每一趟都重传一遍。</summary>
    [GitTheory, InlineData(1), InlineData(4)]
    public async Task 有两个太大的也不能连累别的(int width)
    {
        var server = Git();
        var device = Own(new Rig(server) { Gap = TimeSpan.FromSeconds(15), Width = width });
        for (var at = 0; at < 2; at++) device.Disk.Put(Noise(40_000, at), $"图/{at}.bin");
        for (var at = 0; at < 20; at++) device.Put($"{at}.md", $"第 {at} 篇，水温八十五度");
        server.Plan = ask => FakeGit.IsPush(ask) && ask.Body!.Length > 20_000 ? new Fault.Status(413) : null;
        var report = await device.Sync();
        Assert.Null(report.Stopped);
        Assert.Equal(["图/0.bin", "图/1.bin"], report.Troubles.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(20, server.All.Count);
        Assert.True(server.Count() <= 3 && device.Rests.Count <= 2, $"{server.Count()} 个提交，歇了 {device.Rests.Count} 次");
        Assert.True(Pushes(server) <= 7, $"推了 {Pushes(server)} 次");
        // 没变过的不再传，还是说得出来。
        server.ForgetRequests();
        report = await device.Sync();
        Assert.Equal(0, Pushes(server));
        Assert.Equal(["图/0.bin", "图/1.bin"], report.Troubles.Keys.Order(StringComparer.Ordinal));
        Assert.All(report.Troubles.Values, why => Assert.Contains("太大", why));
        // 写别的也不把它们带上。
        device.Put("0.md", "改过了");
        await device.Sync();
        Assert.Equal((1, "改过了"), (Pushes(server), server.All["0.md"]));
        // 改小了的，当成新的再试。
        device.Disk.Put(Noise(9_000), "图/0.bin");
        report = await device.Sync();
        Assert.Equal(["图/1.bin"], report.Troubles.Keys);
        Assert.Contains("图/0.bin", server.Tree().Keys);
        // 人点了再试，服务器也肯收了。
        server.Plan = null;
        using (var ledger = device.Ledger()) Engine.Forgive(ledger);
        await Fine(device);
        Assert.Equal(22, server.Tree().Count);
    }

    /// <summary>收不了大的，减到传得过去就行；后面的不能一直一个字节一个字节地传。</summary>
    [GitFact]
    public async Task 分小了以后还会变回来()
    {
        var server = Git();
        var device = Own(new Rig(server) { Gap = TimeSpan.FromSeconds(15) });
        device.Disk.Put(Noise(40_000), "图/大.bin");
        for (var at = 0; at < 60; at++) device.Disk.Put(Noise(1_000, at + 1), $"图/{at}.bin");
        server.Plan = ask => FakeGit.IsPush(ask) && ask.Body!.Length > 20_000 ? new Fault.Status(413) : null;
        var report = await device.Sync();
        Assert.Equal(["图/大.bin"], report.Troubles.Keys);
        Assert.Equal(60, server.All.Count);
        Assert.True(server.Count() <= 12, $"{server.Count()} 个提交");
    }

    /// <summary>钟往回拨了两个小时，不能真等两个小时。</summary>
    [GitFact]
    public async Task 钟拨回去了也不会等个没完()
    {
        var (server, disk, books, clock) = (Git(), Scratch(), Scratch(), new Clock());
        using var ledger = new Ledger(books.File("同步.sqlite"));
        var rests = new List<TimeSpan>();
        var engine = new Engine(new Folder(disk.Root), server.Over(server), ledger, "书房")
        {
            Gap = TimeSpan.FromSeconds(15), Now = clock.Now, Rest = (time, _) =>
            {
                rests.Add(time);
                return Task.CompletedTask;
            },
        };
        for (var turn = 0; turn < 3; turn++)
        {
            disk.Put($"第 {turn} 遍", "一.md");
            Fine(await engine.Run());
            clock.Pass(turn == 0 ? -7_200 : 7_200);
        }
        Assert.Equal(3, server.Count());
        Assert.All(rests, rest => Assert.InRange(rest, TimeSpan.Zero, TimeSpan.FromSeconds(15)));
    }

    // 取

    /// <summary>回应一大就断的那种网：文字先到，图慢慢来，断了一批不用全部重来，已经到了的也不再要。</summary>
    [GitFact]
    public async Task 图太多老是断也一趟比一趟多()
    {
        var (server, writer, reader) = (Git(), default(Rig)!, default(Rig)!);
        (writer, reader) = (Device(server), Device(server, "手机"));
        for (var at = 0; at < 3; at++) writer.Put($"{at}.md", $"第 {at} 篇 ![](图/{at}.png)");
        for (var at = 0; at < 6; at++) writer.Disk.Put(Noise(600 << 10, at), $"图/{at}.png");
        await Fine(writer);
        server.ForgetRequests();
        var (landed, twice) = (new HashSet<string>(), new List<string>());
        var over = new Meddler(server, (_, reply) => reply.Body.Length > 1 << 20 ? throw Fault.Broken() : reply, ask =>
        {
            var body = ask.Body?.Text() ?? "";
            if (!body.Contains("deepen 1")) twice.AddRange(landed.Where(id => body.Contains($"want {id}")));
        });
        // 应用一直开着，同一个连接一趟一趟地来。
        var (remote, turns) = (server.Over(over), 0);
        while (turns++ < 6 && reader.Disk.All().Count < 9)
        {
            await reader.Sync(remote);
            if (turns == 1) for (var at = 0; at < 3; at++) Assert.Equal($"第 {at} 篇 ![](图/{at}.png)", reader.Disk.Text($"{at}.md"));
            landed.UnionWith(server.Tree().Where(one => File.Exists(reader.Disk.File(one.Key))).Select(one => one.Value.Id));
        }
        Handy.Same(writer.Disk.All(), reader.Disk.All());
        Assert.Empty(twice);
    }

    /// <summary>一批太大要拆的，用到哪一半才取哪一半，不一下子都堆在内存里。</summary>
    [GitFact]
    public async Task 拆开的用到才取()
    {
        var (server, device) = (Git(), default(Rig)!);
        device = Device(server);
        for (var at = 0; at < 8; at++) device.Put($"{at}.md", $"第 {at} 篇");
        await Fine(device);
        var brought = 0;
        var over = new Meddler(server, (ask, reply) => ask.Body is { } body && !server.IsList(ask) && Encoding.UTF8.GetString(body).Split("want ").Length - 1 is > 0 and var count
            ? count > 2 ? throw new Trouble(TroubleCode.TooLarge, "太大") : ++brought > 0 ? reply : reply : reply);
        var remote = Assert.IsAssignableFrom<IBatching>(server.Over(over));
        await remote.Probe(isWriting: false, CancellationToken.None);
        var files = (await remote.List(CancellationToken.None)).Files.OrderBy(file => file.Path, StringComparer.Ordinal).ToList();
        remote.Expect(files);
        for (var at = 0; at < files.Count; at++)
        {
            Assert.Equal($"第 {at} 篇", (await remote.Read(files[at].Path, files[at].Version, CancellationToken.None)).Data.Text());
            Assert.True(brought <= at / 2 + 1, $"才用到第 {at + 1} 篇，已经取了 {brought} 次");
        }
    }

    // 目录

    /// <summary>同一个文件夹套着放很多遍，几棵小树就能说出一百万个文件。</summary>
    private static void Bomb(FakeGit server, int levels, int width)
    {
        var id = server.Raw("一".Bytes(), "hash-object", "-w", "--stdin").Text().Trim();
        var tree = Make($"100644 blob {id}\ta.md\n");
        for (var level = 0; level < levels; level++) tree = Make(string.Concat(Enumerable.Range(0, width).Select(at => $"040000 tree {tree}\t{at}\n")));
        server.Git("update-ref", "refs/heads/main", server.Git("commit-tree", tree, "-m", "很多"));

        string Make(string lines) => server.Raw(lines.Bytes(), "mktree").Text().Trim();
    }

    [GitFact]
    public async Task 多得放不下的说出来不去硬列()
    {
        var server = Git();
        Bomb(server, 6, 10);
        var remote = Assert.IsType<GitRemote>(server.Over(server));
        var clock = Stopwatch.StartNew();
        // 挑文件夹的时候只是不列，还连得上，好挑里面的一个文件夹。
        var seen = await remote.Survey(CancellationToken.None);
        Assert.Null(seen.Folders);
        Assert.Equal(["main"], seen.Branches);
        await remote.Probe(isWriting: false, CancellationToken.None);
        var trouble = await Assert.ThrowsAsync<Trouble>(() => remote.List(CancellationToken.None));
        Assert.Equal((TroubleCode.TooLarge, "这个仓库里的文件太多"), (trouble.Code, trouble.Message));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }

    [GitFact]
    public async Task 套得太深的不碰别的照常()
    {
        var server = Git();
        server.Commit(("茶.md", "春茶", GitEntry.Plain));
        var deep = server.Git("rev-parse", "main:茶.md");
        var tree = server.Raw($"100644 blob {deep}\ta.md\n".Bytes(), "mktree").Text().Trim();
        for (var level = 0; level < 150; level++) tree = server.Raw($"040000 tree {tree}\td\n".Bytes(), "mktree").Text().Trim();
        var top = server.Raw($"100644 blob {deep}\t茶.md\n040000 tree {tree}\t深\n".Bytes(), "mktree").Text().Trim();
        server.Git("update-ref", "refs/heads/main", server.Git("commit-tree", top, "-p", "main", "-m", "很深"));
        var device = Device(server);
        var report = await Fine(device);
        Assert.Contains("太深", Assert.Single(report.Untouched).Why);
        Handy.Same(new Dictionary<string, string> { ["茶.md"] = "春茶" }, device.Disk.All());
        device.Put("茶.md", "秋茶");
        await Fine(device);
        Assert.Equal((deep, "秋茶"), (server.Git("rev-parse", "main:深/" + string.Concat(Enumerable.Repeat("d/", 150)) + "a.md"), server.Git("show", "main:茶.md")));
    }

    // 落盘

    /// <summary>真的磁盘上落一次盘要好几毫秒，几百篇不能一篇落一次。中间断了，到了的也算数。</summary>
    [GitFact]
    public async Task 取几百篇只落几次盘()
    {
        var server = Git();
        var writer = Own(new Rig(server) { Width = 4 });
        for (var at = 0; at < 400; at++) writer.Put($"第 {at % 8} 夹/{at}.md", $"第 {at} 篇");
        await Fine(writer);
        var (disk, books) = (Scratch(), Scratch());
        using (var ledger = new Ledger(books.File("同步.sqlite")))
        {
            Fine(await new Engine(new Folder(disk.Root), server.Over(server), ledger, "手机").Run());
            Assert.True(ledger.Commits < 20, $"落了 {ledger.Commits} 次");
            Assert.Equal(400, ledger.Bases().Count);
        }
        Handy.Same(writer.Disk.All(), disk.All());
    }

    [GitFact]
    public async Task 取到一半停下的都记下了()
    {
        var server = Git();
        var writer = Own(new Rig(server) { Width = 4 });
        for (var at = 0; at < 400; at++) writer.Put($"{at}.md", $"第 {at} 篇");
        await Fine(writer);
        var (disk, books, done) = (Scratch(), Scratch(), 0);
        using var stop = new CancellationTokenSource();
        using (var ledger = new Ledger(books.File("同步.sqlite")))
        {
            var engine = new Engine(new Folder(disk.Root), server.Over(server), ledger, "手机")
            {
                Progress = (_, _) =>
                {
                    if (++done == 300) stop.Cancel();
                },
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.Run(stop.Token));
        }
        var here = disk.All();
        Assert.InRange(here.Count, 300, 399);
        using (var ledger = new Ledger(books.File("同步.sqlite")))
        {
            Assert.Equal(here.Keys.Order(StringComparer.Ordinal), ledger.Bases().Keys.Order(StringComparer.Ordinal));
        }
    }
}
