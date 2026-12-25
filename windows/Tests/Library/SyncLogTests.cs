using System.Diagnostics;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>同步记录：做过事的每趟一行，下面是一个个文件；什么都没做的一个字都不写。</summary>
public class SyncLogTests : HabitBench
{
    private static List<(SyncPass Pass, List<SyncStep> Steps)> Read(Rig device)
    {
        using var ledger = device.Ledger();
        return ledger.Passes(10_000).ConvertAll(pass => (pass, ledger.Steps(pass.Id)));
    }

    private static string Lines(IEnumerable<SyncStep> steps) => string.Join('\n', steps.OrderBy(step => step.Kind).ThenBy(step => step.Path, Paths.Sorting).Select(SyncText.Of));

    [Theory, Kinds]
    public async Task 做了什么都记下来(int kind)
    {
        var server = Server(kind);
        var (one, two) = (Own(new Rig(server)), Own(new Rig(server) { Name = "手机" }));
        two.Put(Notes);
        await Settle(two);
        await Settle(one);
        Assert.Equal((Notes.Count, 0, 0, null), (Read(one)[^1].Pass.Taken, Read(one)[^1].Pass.Sent, Read(one)[^1].Pass.Removed, Read(one)[^1].Pass.Why));
        Assert.Equal((0, Notes.Count), (Read(two)[^1].Pass.Taken, Read(two)[^1].Pass.Sent));
        var before = Read(one).Count;
        using (var ledger = one.Ledger())
        {
            var commits = ledger.Commits;
            for (var turn = 0; turn < 3; turn++) await one.Sync();
            Assert.Equal(commits, ledger.Commits);
        }
        // 什么都没做的不记。
        Assert.Equal(before, Read(one).Count);

        one.Put("茶/一.md", Notes["茶/一.md"] + "\n书房写的");
        Delete(one, "工作/会议.md");
        two.Put("茶/一.md", "手机写的\n\n" + Notes["茶/一.md"]);
        two.Put("茶/图/壶.png", "手机换的");
        one.Put("茶/图/壶.png", "书房换的");
        Delete(two, "茶/二.md");
        Move(two, "工作/旧/存.md", "工作/存.md");
        await Settle(two);
        await Settle(one);
        var steps = Read(one).Take(Read(one).Count - before).SelectMany(one => one.Steps).ToList();
        var copy = one.Disk.All().Single(file => file.Value == "书房换的").Key;
        Assert.Contains(new SyncStep(StepKind.Taken, "茶/一.md"), steps);
        Assert.Contains(new SyncStep(StepKind.Sent, "茶/一.md"), steps);
        Assert.Contains(new SyncStep(StepKind.Trashed, "茶/二.md"), steps);
        Assert.Contains(new SyncStep(StepKind.Removed, "工作/会议.md"), steps);
        Assert.Contains(new SyncStep(StepKind.Moved, "工作/旧/存.md", "工作/存.md"), steps);
        Assert.Contains(new SyncStep(StepKind.Split, copy), steps);
        Assert.Contains(new SyncStep(StepKind.Sent, copy), steps);
        Assert.DoesNotContain(steps, step => step.Kind == StepKind.Failed);
        Assert.Equal(2, Read(one).Take(Read(one).Count - before).Sum(one => one.Pass.Removed));
    }

    /// <summary>没成的写明原因；一直是同一个原因的只有一行，写着从什么时候到什么时候；一个一个没成的列在下面。</summary>
    [Fact]
    public async Task 没成的原因只说一遍()
    {
        var server = new FakeDav();
        var one = Rig(server);
        one.Put(Six);
        await Settle(one);
        var before = Read(one).Count;
        server.Plan = _ => new Fault.Lost();
        for (var turn = 0; turn < 5; turn++)
        {
            one.Clock.Pass(60);
            await one.TrySync();
        }
        var all = Read(one);
        Assert.Equal((before + 1, "断了", null, 0), (all.Count, all[0].Pass.Why, all[0].Pass.Until, all[0].Steps.Count));
        Assert.Equal("断了", all[0].Pass.Summary);
        server.Plan = null;
        one.Clock.Pass(60);
        await one.Sync();
        all = Read(one);
        // 好了，什么也没做：不另起一行，只在那一行上写到这会儿为止。
        Assert.Equal((before + 1, 300), (all.Count, (int)(all[0].Pass.Until! - all[0].Pass.Date).Value.TotalSeconds));

        one.Put("0.md", "改过");
        one.Put("1.md", "改过");
        one.Put("2.md", "改过");
        server.Plan = ask => ask.Method == "PUT" && !ask.Url.AbsolutePath.EndsWith("/2.md", StringComparison.Ordinal) && ask.Body!.Text() == "改过" ? new Fault.Status(507) : null;
        for (var turn = 0; turn < 3; turn++)
        {
            one.Clock.Pass(60);
            await one.Sync();
        }
        all = Read(one);
        Assert.Equal(before + 2, all.Count);
        Assert.True(all[0].Pass is { Failed: 3, Why: not null } && all[0].Pass.Why!.StartsWith("3 个没同步成", StringComparison.Ordinal), all[0].Pass.Summary);
        Assert.Contains(all[0].Steps, step => step is { Kind: StepKind.Failed, Path: "0.md" } && step.Why!.Contains("没有空间"));
        // 让歇几秒每次都不一样，也是同一个原因。
        server.Plan = null;
        await one.Sync();
        var count = Read(one).Count;
        foreach (var left in (int[])[30, 20, 10]) await Assert.ThrowsAsync<Trouble>(() => one.Sync(over: new Meddler(server, before: _ => throw new Trouble(TroubleCode.Busy, $"让歇一会儿，过 {left} 秒再试") { Wait = TimeSpan.FromSeconds(left) })));
        Assert.Equal((count + 1, "让歇一会儿"), (Read(one).Count, Read(one)[0].Pass.Why));
    }

    /// <summary>半路被关掉：做过的都在，账本也没坏。</summary>
    [Theory, Kinds]
    public async Task 半路被关掉也留得下做过的(int kind)
    {
        var server = Server(kind);
        var (one, two) = (Own(new Rig(server)), Own(new Rig(server) { Name = "手机" }));
        for (var at = 0; at < 30; at++) two.Put($"{at}.md", $"第 {at} 篇\n");
        await Settle(two);
        var count = 0;
        await one.TrySync(new Meddler(server, before: ask =>
        {
            if (++count > (kind == 2 ? 6 : 20)) throw new OperationCanceledException();
        }));
        var (done, said) = (one.Disk.All().Keys.Order().ToList(), Read(one).SelectMany(pass => pass.Steps).Select(step => step.Path).Order().ToList());
        Assert.Equal(done, said);
        await Settle(one);
        Assert.Equal(30, Read(one).Sum(pass => pass.Pass.Taken));
    }

    /// <summary>留三十天、最多两千趟；一趟里两千个文件，记它几乎不花时间。</summary>
    [Fact]
    public void 留多久留多少花多少时间()
    {
        using var ledger = new Ledger(Scratch().File("同步.sqlite"));
        var now = new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);
        void Once(string path)
        {
            var journal = new Journal(ledger, () => now, () => []);
            journal.Add(StepKind.Sent, path);
            journal.End(null);
        }
        Once("很久以前.md");
        now = now.AddDays(29);
        Once("二十九天前.md");
        now = now.AddDays(2);
        Once("今天.md");
        Assert.Equal(["今天.md", "二十九天前.md"], ledger.Passes(10).Select(pass => ledger.Steps(pass.Id).Single().Path));
        for (var at = 0; at < 2_100; at++) Once($"{at}.md");
        Assert.Equal((2_000, "2099.md", "100.md"), (ledger.Passes(9_999).Count, ledger.Steps(ledger.Passes(1)[0].Id)[0].Path, ledger.Steps(ledger.Passes(9_999)[^1].Id)[0].Path));
        // 往下翻。
        var first = ledger.Passes(5);
        Assert.Equal(ledger.Passes(10).Skip(5), ledger.Passes(5, first[^1].Id));

        var commits = ledger.Commits;
        var watch = Stopwatch.StartNew();
        var busy = new Journal(ledger, () => now, () => []);
        for (var at = 0; at < 2_000; at++) busy.Add(StepKind.Taken, $"文件夹/第 {at} 篇.md");
        busy.End(null);
        Assert.True(watch.ElapsedMilliseconds < 1_000, $"记两千个用了 {watch.ElapsedMilliseconds} 毫秒");
        Assert.InRange(ledger.Commits - commits, 1, 20);
        Assert.Equal(2_000, ledger.Passes(1)[0].Taken);
    }

    /// <summary>从资料库里看、整份写成文字：没有正文，没有账号、密码、令牌，网址里带的也去掉。断开换了服务器，以前的记录还看得到。</summary>
    [Fact]
    public async Task 整份写成文字没有不该有的()
    {
        var server = new FakeDav();
        server.Put("不能出现在记录里的正文\n", "茶/一.md");
        var library = Library(Scratch(), transport: server);
        var place = (await library.AddRemote("家里", new Origin.WebDav(FakeDav.Address, "小陈"), "密码")).Id;
        await library.Refresh(place);
        await library.Create(place, "茶", "二", "也是正文\n");
        server.Plan = ask => ask.Method == "PUT" ? throw new Trouble(TroubleCode.BadServer, "服务器说：https://小陈小陈:密码密码@nas/ 不行，Bearer abcdefghijk，用的是 ghp_abc123 和 小陈小陈") : null;
        await library.Refresh(place);
        server.Plan = null;
        await library.Refresh(place);
        var passes = await library.SyncLog(place);
        Assert.Equal(3, passes.Count);
        Assert.Equal([new SyncStep(StepKind.Taken, "茶/一.md")], await library.SyncLog(place, passes[2]));
        Assert.Equal(["收 1 个", "传 1 个"], [passes[2].Summary, passes[0].Summary]);
        Assert.Single(await library.SyncLog(place, 1, passes[1].Id));
        var text = await library.SyncLogText(place);
        Assert.StartsWith("家里 的同步记录\n", text);
        Assert.Contains("收  茶/一.md\n", text);
        Assert.Contains("没成  茶/二.md：服务器说：https://…nas/ 不行，Bearer …，用的是 … 和 …", text.Replace("小陈小陈", "…"));
        Assert.DoesNotContain("正文", text);
        foreach (var word in (string[])["密码", "abcdefghijk", "ghp_abc123", "@nas"]) Assert.DoesNotContain(word, text);
        var own = (await library.AddOwn("本机")).Id;
        Assert.Empty(await library.SyncLog(own));
        Assert.Equal("", await library.SyncLogText(own));
    }
}
