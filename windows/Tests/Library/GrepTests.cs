using System.Diagnostics;
using Markio.Tests.Text;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>照字面找，几个文件一起换，还能撤销。</summary>
public class GrepTests : LibraryBench
{
    private static async Task<List<FileHits>> Every(FileLibrary library, Query query, Scope? scope = null, string only = "")
    {
        var all = new List<FileHits>();
        await foreach (var one in library.Grep(query, scope, new Glob(only))) all.Add(one);
        return all;
    }

    private Task<Desk> Tea() => Desk(
        ("第2节.md", "春茶一两\n春茶二两\n"), ("第10节.md", "无\n春茶\n"), ("茶/绿茶.md", "第一行\r\n喝春茶，再喝春茶。\r\n"), ("茶/1.yaml", "name: 春茶\n"),
        ("归档/旧.md", "春茶\n"), ("站点/package.json", "{}"), ("站点/node_modules/b/README.md", "春茶\n"));

    [Fact]
    public async Task 照树里的顺序说得出哪一行哪一个字()
    {
        var desk = await Tea();
        var all = await Every(desk.Library, new Query("春茶"), only: "!归档/**");
        Assert.Equal(["茶/1.yaml", "茶/绿茶.md", "第2节.md", "第10节.md"], all.Select(file => file.Path));
        Assert.Equal([new LineHit(new Span(6, 8), 1, 7, "name: 春茶", new Span(6, 8))], all[0].Hits);
        Assert.Equal([new LineHit(new Span(6, 8), 2, 2, "喝春茶，再喝春茶。", new Span(1, 3)), new LineHit(new Span(11, 13), 2, 7, "喝春茶，再喝春茶。", new Span(6, 8))], all[1].Hits);
        Assert.Equal((await desk.Id("茶/绿茶.md"), null), (all[1].Doc, all[0].Doc));
        Assert.Equal([1, 2], all[2].Hits.Select(hit => hit.Line));
    }

    [Fact]
    public async Task 只在说好的地方找()
    {
        var desk = await Tea();
        Assert.Equal(["茶/1.yaml", "茶/绿茶.md"], await In(new Scope.InFolder(desk.Place, "茶")));
        Assert.Equal(["茶/1.yaml"], await In(new Scope.InPlace(desk.Place), "*.yaml"));
        // 依赖和产物平时不找，指明了在那里面才找。
        Assert.Empty(await In(new Scope.InFolder(desk.Place, "站点")));
        Assert.Equal(["站点/node_modules/b/README.md"], await In(new Scope.InFolder(desk.Place, "站点/node_modules")));
        var away = Scratch();
        away.Put("外面的春茶\n", "外.md");
        var (loose, green) = ((await desk.Library.OpenFile(away.File("外.md"))).Id, await desk.Id("茶/绿茶.md"));
        var open = await Every(desk.Library, new Query("春茶"), new Scope.InDocs([loose, green, loose, Guid.NewGuid()]));
        Assert.Equal([("外.md", loose), ("茶/绿茶.md", green)], open.Select(file => (file.Path, file.Doc!.Value)));
        await Refuses(() => Every(desk.Library, new Query("茶"), new Scope.InPlace(Guid.NewGuid())));
        Assert.Contains("(", (await Refuses(() => Every(desk.Library, new Query("(", IsRegex: true)))).Message);

        async Task<IEnumerable<string>> In(Scope scope, string only = "") => (await Every(desk.Library, new Query("春茶"), scope, only)).Select(file => file.Path);
    }

    [Fact]
    public async Task 长的一行只留前后一段()
    {
        var desk = await Desk(("长.md", $"短\n{new string('字', 300)}针{"𠮷".Repeat(100)}\n"));
        var hit = Assert.Single(Assert.Single(await Every(desk.Library, new Query("针"))).Hits);
        Assert.Equal($"…{new string('字', 120)}针{"𠮷".Repeat(60)}…", hit.Text);
        Assert.Equal((new Span(121, 122), 301, 2), (hit.Mark, hit.Column, hit.Line));
        var lines = Assert.Single(Assert.Single(await Every(desk.Library, new Query("短\n字"))).Hits);
        Assert.Equal(("短", new Span(0, 1), new Span(0, 3)), (lines.Text, lines.Mark, lines.Range));
    }

    [Fact]
    public async Task 不是文字的不找_认不出编码的说一声()
    {
        var desk = await Desk(("a.md", "春茶\n"), ("说明", "春茶\n"));
        desk.Folder.Put([0, .. "春茶".Bytes()], "c.bin");
        desk.Folder.Put("春茶", "d.png");
        desk.Folder.Put([0x61, 0xFF, 0x62], "e.txt");
        await desk.Library.Refresh(desk.Place);
        var all = await Every(desk.Library, new Query("春茶"));
        Assert.Equal(["a.md", "说明"], all.Where(file => file.Hits.Count > 0).Select(file => file.Path).Order(StringComparer.Ordinal));
        Assert.Equal([("e.txt", "认不出是什么编码")], all.Where(file => file.Skipped is not null).Select(file => (file.Path, file.Skipped!)));
    }

    /// <summary>还在云盘上的不去碰，一碰就要下载。</summary>
    [Fact]
    public void 没下载的说一声()
    {
        var disk = Scratch();
        disk.Put("春茶", "a.md");
        var target = new GrepTarget(Guid.NewGuid(), "a.md", null, 6, IsAway: true, new Folder(disk.Root));
        Assert.Equal("还没下载到这台电脑上", target.Find(new Finder(new Query("春茶")), default)!.Skipped);
    }

    [Fact]
    public async Task 账号块里的不给看也换不到()
    {
        const string text = "春茶\n\n```server\npassword: 春茶\n```\n\n春茶\n";
        var desk = await Desk(("a.md", text));
        var found = await Every(desk.Library, new Query("春茶"));
        Assert.Equal([1, 7], Assert.Single(found).Hits.Select(hit => hit.Line));
        await desk.Library.Replace(found, new Query("春茶"), "酒");
        Assert.Equal("酒\n\n```server\npassword: 春茶\n```\n\n酒\n", desk.Folder.Text("a.md"));
    }

    [Fact]
    public async Task 取一点找一点停下来接着找()
    {
        var desk = await Desk([.. Enumerable.Range(0, 400).Select(at => ($"{at}.md", $"春茶 {at}\n"))]);
        await using var stream = desk.Library.Grep(new Query("春茶")).GetAsyncEnumerator();
        for (var at = 0; at < 100; at++) Assert.Equal((true, $"{at}.md"), (await stream.MoveNextAsync(), stream.Current.Path));
        // 停着的时候变了的，接着找看得到。
        desk.Folder.Put("没有了\n", "399.md");
        var rest = 0;
        while (await stream.MoveNextAsync()) rest++;
        Assert.Equal(299, rest);
    }

    [Fact]
    public async Task 随时停得下来()
    {
        var desk = await Desk(("a.txt", new string('a', 400_000)), ("b.txt", new string('a', 400_000)));
        using var stop = new CancellationTokenSource();
        var work = Task.Run(async () =>
        {
            await foreach (var _ in desk.Library.Grep(new Query("(?:a|aa)+(?<!q)$c", IsRegex: true), cancel: stop.Token)) { }
        });
        await Task.Delay(100);
        var clock = Stopwatch.StartNew();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"等了 {clock.Elapsed}");
    }

    [Fact]
    public async Task 刚打开应用名单不全也找得全()
    {
        var desk = await Tea();
        await desk.Library.DisposeAsync();
        Assert.Equal(5, (await Every(Library(desk.Home), new Query("春茶"))).Count);
    }

    /// <summary>有一处够不着，先说出来，别处的照样找。</summary>
    [Fact]
    public async Task 一处够不着别处照样找()
    {
        var (desk, other) = (await Desk(("a.md", "茶\n")), Scratch());
        other.Put("茶\n", "b.md");
        var far = (await desk.Library.AddFolder(other.Root, "外面")).Id;
        await desk.Library.DisposeAsync();
        Directory.Move(other.Root, other.Root + "拔了");
        var found = await Every(Library(desk.Home), new Query("茶"));
        Directory.Move(other.Root + "拔了", other.Root);
        Assert.Equal([(far, true, 0), (desk.Place, false, 1)], found.Select(file => (file.Place, file.Skipped is not null, file.Hits.Count)));
    }

    // 换

    [Fact]
    public async Task 换掉留旧的能撤销()
    {
        var files = new Dictionary<string, string> { ["一.md"] = "春茶、春茶\n", ["二.txt"] = "春茶\r\n", ["三.md"] = "黄酒\n" };
        var desk = await Desk([.. files.Select(one => (one.Key, one.Value))]);
        var (one, heard, query) = (await desk.Id("一.md"), Listen(desk.Library), new Query("春茶"));
        var report = await desk.Library.Replace(await Every(desk.Library, query), query, "绿茶（新）");
        Assert.Equal((3, 0, true), (report.Count, report.Skipped.Count, report.CanUndo));
        var changed = new Dictionary<string, string> { ["一.md"] = "绿茶（新）、绿茶（新）\n", ["二.txt"] = "绿茶（新）\r\n", ["三.md"] = "黄酒\n" };
        Handy.Same(changed, desk.Folder.All());
        await Handy.Until(() => Task.FromResult(heard(new LibraryEvent.Incoming(one))), "开着的跟着变");
        Assert.Single(await desk.Search("绿茶"));
        foreach (var file in report.Files) Assert.Equal([files[file.Path]], (await desk.Library.History(file.Doc)).Select(old => old.Text));
        var back = await desk.Library.Undo(report);
        Assert.Equal(3, back.Count);
        Handy.Same(files, desk.Folder.All());
        // 撤销也能撤销，就是重做。
        Assert.Equal(3, (await desk.Library.Undo(back)).Count);
        Handy.Same(changed, desk.Folder.All());
    }

    [Fact]
    public async Task 正则里的组()
    {
        var desk = await Desk(("a.txt", "2026-12-23, 2027-01-02\n"));
        var query = new Query(@"(\d+)-(\d+)-(\d+)", IsRegex: true);
        var found = await Every(desk.Library, query);
        Assert.Equal(["23/12", "02/01"], found[0].Hits.Select(hit => hit.Replaced(query, "$3/$2")));
        var report = await desk.Library.Replace(found, query, @"$3/$2\t$1");
        Assert.Equal("23/12\t2026, 02/01\t2027\n", desk.Folder.Text("a.txt"));
        await desk.Library.Undo(report);
        Assert.Equal("2026-12-23, 2027-01-02\n", desk.Folder.Text("a.txt"));
    }

    [Fact]
    public async Task 去掉的不换后来改过的跳过()
    {
        var (desk, query) = (await Desk(("a.md", "茶 茶 茶\n"), ("b.md", "茶\n"), ("c.md", "茶\n"), ("d.md", "茶\n")), new Query("茶"));
        var found = await Every(desk.Library, query);
        found[0] = found[0] with { Hits = [found[0].Hits[0], found[0].Hits[2]] };
        desk.Folder.Put("前面多了字 茶\n", "b.md");
        desk.Folder.Put("茶，后面多了字\n", "c.md");
        File.Delete(desk.Folder.File("d.md"));
        var report = await desk.Library.Replace(found, query, "酒");
        Assert.Equal(["a.md", "c.md"], report.Files.Select(file => file.Path));
        Assert.Equal(3, report.Count);
        Assert.Equal(["b.md", "d.md"], report.Skipped.Select(file => file.Path));
        Assert.Equal("后来又改过", report.Skipped[0].Why);
        Handy.Same(new Dictionary<string, string> { ["a.md"] = "酒 茶 酒\n", ["b.md"] = "前面多了字 茶\n", ["c.md"] = "酒，后面多了字\n" }, desk.Folder.All());
        // 撤销以前又改过的那一个不动它。
        await desk.Edit("c.md", "又写了\n");
        var back = await desk.Library.Undo(report);
        Assert.Equal(["a.md"], back.Files.Select(file => file.Path));
        Assert.Equal([("c.md", "后来又改过")], back.Skipped.Select(file => (file.Path, file.Why)));
        Assert.Equal(("茶 茶 茶\n", "又写了\n"), (desk.Folder.Text("a.md"), desk.Folder.Text("c.md")));
    }

    [Fact]
    public async Task 不能动的说为什么()
    {
        var (desk, query) = (await Desk(("a.md", "茶\n"), ("b.txt", "茶\n")), new Query("茶"));
        byte[] old = [0xB2, 0xE8, 0xD2, 0xB6, 0xC4, 0xE3, 0xBA, 0xC3];
        desk.Folder.Put(old, "旧.txt");
        await desk.Library.Refresh(desk.Place);
        var found = await Every(desk.Library, query);
        Assert.Equal(3, found.Count);
        var opened = await desk.Library.Open("b.txt", desk.Place);
        await desk.Library.Keep(Rescue.Of(opened.Card, "没存进去\n", opened.Text, opened.Version));
        // 老编码里放不下的字，不悄悄换编码。
        var report = await desk.Library.Replace(found, query, "\uE5E5");
        Assert.Equal(["a.md"], report.Files.Select(file => file.Path));
        Assert.Equal("还有没存进去的字", report.Skipped.Single(file => file.Path == "b.txt").Why);
        Assert.Contains("GB18030", report.Skipped.Single(file => file.Path == "旧.txt").Why);
        Assert.Equal(old, File.ReadAllBytes(desk.Folder.File("旧.txt")));
        await desk.Library.SetReadOnly(desk.Place, true);
        var locked = await desk.Library.Undo(report);
        Assert.Equal((0, "“资料”设成了只看不改"), (locked.Files.Count, Assert.Single(locked.Skipped).Why));
    }

    [Fact]
    public async Task 改过名以后还撤销得了_外面的文件也能换()
    {
        var (desk, away, query) = (await Desk(("a.md", "茶\n")), Scratch(), new Query("茶"));
        var report = await desk.Library.Replace(await Every(desk.Library, query), query, "酒");
        await desk.Library.Move("a.md", "b.md", desk.Place);
        Assert.Equal(["b.md"], (await desk.Library.Undo(report)).Files.Select(file => file.Path));
        Assert.Equal("茶\n", desk.Folder.Text("b.md"));
        away.Put("茶\n", "外.txt");
        var id = (await desk.Library.OpenFile(away.File("外.txt"))).Id;
        report = await desk.Library.Replace(await Every(desk.Library, query, new Scope.InDocs([id])), query, "酒");
        Assert.Equal((1, "酒\n"), (report.Count, away.Text("外.txt")));
        Assert.Equal(["茶\n"], (await desk.Library.History(id)).Select(old => old.Text));
        await desk.Library.Undo(report);
        Assert.Equal("茶\n", away.Text("外.txt"));
        Assert.Equal(["外.txt"], away.All().Keys);
    }

    [Fact]
    public async Task 换到一半停下来说得清哪些没改()
    {
        var (desk, query) = (await Desk(("a.md", "茶\n"), ("b.md", "茶\n")), new Query("茶"));
        using var stop = new CancellationTokenSource();
        var found = await Every(desk.Library, query);
        await stop.CancelAsync();
        var report = await desk.Library.Replace(found, query, "酒", stop.Token);
        Assert.Equal((0, 2), (report.Files.Count, report.Skipped.Count));
        Handy.Same(new Dictionary<string, string> { ["a.md"] = "茶\n", ["b.md"] = "茶\n" }, desk.Folder.All());
    }

    // 标签改名

    [Fact]
    public void 标签改名几端一样的用例()
    {
        foreach (var item in Case.Load("retag.json", "old", "new", "text", "out", "isInvalid"))
        {
            if (item.Has("isInvalid"))
            {
                Assert.Equal(TroubleCode.InvalidName, Assert.Throws<Trouble>(() => new Retag(item.Text("old"), item.Text("new"))).Code);
                continue;
            }
            var text = item.Text("text");
            Assert.Equal((item.Name, item.TryText("out") ?? text), (item.Name, Edits.Apply(new Retag(item.Text("old"), item.Text("new")).Edits(text), text)));
        }
    }

    [Fact]
    public async Task 标签全库一起改还能撤销()
    {
        var files = new Dictionary<string, string> { ["a.md"] = "#项目 #项目/甲\n", ["b.md"] = "---\ntags: [项目]\n---\n", ["c.md"] = "`#项目`\n", ["d.md"] = "#茶\n" };
        var desk = await Desk([.. files.Select(one => (one.Key, one.Value))]);
        var report = await desk.Library.RenameTag("项目", "工程");
        Assert.Equal((3, 0), (report.Count, report.Skipped.Count));
        Assert.Equal(("#工程 #工程/甲\n", "---\ntags: [工程]\n---\n", files["c.md"]), (desk.Folder.Text("a.md"), desk.Folder.Text("b.md"), desk.Folder.Text("c.md")));
        Assert.Equal(["工程", "工程/甲", "茶"], (await desk.Library.Tags()).Select(tag => tag.Name).Order(StringComparer.Ordinal));
        Assert.Equal(3, (await desk.Library.Undo(report)).Count);
        Handy.Same(files, desk.Folder.All());
        await Refuses(() => desk.Library.RenameTag("项目", "两 个"));
    }

    /// <summary>约定是一万个文件 50 MB 一秒，界限放宽到三倍。没优化的那种只跑五百个。</summary>
    [Fact]
    public async Task 一万个文件很快找完()
    {
#if DEBUG
        const int count = 500;
#else
        const int count = 10_000;
#endif
        var (folder, home, body) = (Scratch(), Scratch(), "春夏秋冬风花雪月，山水云雨 tea and wine，书画琴棋诗歌日记周报会议项目计划总结。\n".Repeat(45));
        for (var at = 0; at < count; at++) folder.Put($"# 第 {at} 篇\n{body}{(at % 100 == 0 ? "Needle 针\n" : "")}", $"{at % 50}/第{at}篇.md");
        var library = Library(home);
        await library.Refresh((await library.AddFolder(folder.Root)).Id);
        foreach (var query in (Query[])[new("needle"), new("针", IsCaseSensitive: true), new("needle", IsWholeWord: true), new("n[e]+dle", IsRegex: true), new("茶")])
        {
            var (best, found) = (double.MaxValue, 0);
            // 别的测试同时在抢处理器，取最快的一次。
            for (var turn = 0; turn < 3; turn++)
            {
                var clock = Stopwatch.StartNew();
                found = (await Every(library, query)).Count;
                best = Math.Min(best, clock.Elapsed.TotalMilliseconds);
            }
            Console.WriteLine($"{count} 个文件里找 {query.Words}：{best:F0} ms，{found} 个文件");
            Assert.Equal(query.Words == "茶" ? 0 : count / 100, found);
            Assert.True(best < 3000, $"{query.Words} 用了 {best}");
        }
    }
}
