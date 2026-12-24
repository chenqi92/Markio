using System.Diagnostics;
using Markio.Tests.Writing;
using Xunit;

namespace Markio.Tests.Library;

/// <summary>什么时候推、什么时候不推：停笔才推，离开就推，推不动的不一直敲门。</summary>
public class GitTimingTests : GitPlaceBench
{
    [GitFact]
    public async Task 停笔才推一直写就一直等一次推完()
    {
        var pause = TimeSpan.FromMilliseconds(700);
        var (kit, pushed) = await Awake(Still with { Pause = pause, Gap = TimeSpan.Zero, Settle = TimeSpan.Zero });
        var began = Stopwatch.GetTimestamp();
        long last = 0;
        for (var turn = 0; turn < 6; turn++)
        {
            await kit.Desk.Edit(turn % 2 == 0 ? "一.md" : "二.md", $"写到第 {turn} 遍");
            last = Stopwatch.GetTimestamp();
            await Task.Delay(200);
        }
        Assert.True(Stopwatch.GetElapsedTime(began) > pause);
        Assert.Empty(pushed);
        await Handy.Until(() => Task.FromResult(kit.Server.All["二.md"] == "写到第 5 遍"));
        Assert.Equal("写到第 4 遍", kit.Server.All["一.md"]);
        // 数到最后一笔之后才推，而且只推了一次。
        Assert.True(Stopwatch.GetElapsedTime(last, Assert.Single(pushed)) >= pause - TimeSpan.FromMilliseconds(30));
        await Handy.Until(async () => !(await kit.Status()).IsSyncing);
        Assert.Equal(2, kit.Server.Count());
    }

    /// <summary>正写着的时候，别人的照样进来，自己的不出去。</summary>
    [GitFact]
    public async Task 还没停笔的时候只收()
    {
        var (kit, pushed) = await Awake(Still with { Pause = Ever, Gap = TimeSpan.Zero, Sync = TimeSpan.FromMilliseconds(100) });
        await kit.Desk.Edit("一.md", "春茶一两");
        kit.Server.Commit(("二.md", "黄酒二两", GitEntry.Plain));
        await Handy.Until(async () => (await kit.Library.Open(await kit.Desk.Id("二.md"))).Text == "黄酒二两");
        kit.Server.ForgetRequests();
        await Handy.Until(() => Task.FromResult(kit.Server.Requests.Count > 3));
        Assert.Empty(pushed);
        Assert.Equal(1, await kit.Library.Unsent(kit.Place));
        // 关掉再打开，没推的接着推，不用再写一笔。
        await kit.Library.Stop();
        var library = Library(kit.Desk.Home, kit.Secrets, kit.Server, Still with { Pause = TimeSpan.FromMilliseconds(300), Gap = TimeSpan.Zero, Sync = TimeSpan.FromMilliseconds(100) });
        library.Start();
        await Handy.Until(() => Task.FromResult(kit.Server.All["一.md"] == "春茶一两"));
    }

    [GitFact]
    public async Task 离开这一篇切到后台点了同步都马上推()
    {
        var (kit, pushed) = await Awake(Still with { Pause = Ever, Gap = TimeSpan.Zero });
        var id = await kit.Desk.Id("一.md");
        // 没写过的，离开也不去敲门。
        await kit.Library.Depart(id);
        await kit.Library.Flush();
        Assert.Empty(kit.Server.Requests);

        await kit.Desk.Edit("一.md", "离开这一篇");
        await kit.Library.Depart(id);
        await Handy.Until(() => Task.FromResult(kit.Server.All["一.md"] == "离开这一篇"));
        await Handy.Until(async () => !(await kit.Status()).IsSyncing);
        await kit.Desk.Edit("一.md", "切到后台");
        await kit.Library.Flush();
        Assert.Equal("切到后台", kit.Server.All["一.md"]);
        await kit.Desk.Edit("一.md", "点了同步");
        await kit.Refresh();
        Assert.Equal("点了同步", kit.Server.All["一.md"]);
        Assert.Equal(3, pushed.Count);
    }

    /// <summary>从界面这一层看：换到别的一篇、关掉这一篇，就算离开了。</summary>
    [GitTheory, InlineData(true), InlineData(false)]
    public async Task 换到别的一篇就推(bool isClosing)
    {
        var (kit, _) = await Awake(Still with { Pause = Ever, Gap = TimeSpan.Zero });
        var model = new AppModel(kit.Library, new Memory()) { IsDesk = true };
        await model.Refresh();
        var (one, two) = (await kit.Desk.Id("一.md"), await kit.Desk.Id("二.md"));
        model.Doc = one;
        await kit.Desk.Edit("一.md", "写好了");
        await Task.Delay(300);
        Assert.Equal("春茶", kit.Server.All["一.md"]);
        if (isClosing) await model.Tidy(one);
        else model.Doc = two;
        await Handy.Until(() => Task.FromResult(kit.Server.All["一.md"] == "写好了"));
    }

    /// <summary>别的程序写的也一样：正写着的不推半句话，停下来才推一次。</summary>
    [GitFact]
    public async Task 别的程序正写着的也等停笔()
    {
        var pause = TimeSpan.FromMilliseconds(700);
        var (kit, pushed) = await Awake(Still with { Pause = pause, Gap = TimeSpan.Zero, Sync = TimeSpan.FromMilliseconds(50) });
        var file = await kit.File("一.md");
        long last = 0;
        for (var turn = 0; turn < 6; turn++)
        {
            File.WriteAllText(file, $"写到第 {turn} 遍");
            last = Stopwatch.GetTimestamp();
            await Task.Delay(200);
        }
        Assert.Empty(pushed);
        await Handy.Until(() => Task.FromResult(kit.Server.All["一.md"] == "写到第 5 遍"));
        Assert.True(Stopwatch.GetElapsedTime(last, Assert.Single(pushed)) >= pause - TimeSpan.FromMilliseconds(30));
        // 新的、改了名的、删了又补的都一样。
        File.WriteAllText(await kit.File("新.md"), "新的");
        await Task.Delay(300);
        Assert.Single(pushed);
        await Handy.Until(() => Task.FromResult(kit.Server.All.ContainsKey("新.md")));
        // 时间写在以后的，等不到停笔，不能一直不推。
        File.WriteAllText(file, "时间不对的");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(1));
        await Handy.Until(() => Task.FromResult(kit.Server.All["一.md"] == "时间不对的"));
    }

    [GitFact]
    public async Task 点了同步别的程序刚写的也马上推()
    {
        var (kit, pushed) = await Awake(Still with { Pause = Ever, Gap = TimeSpan.Zero });
        File.WriteAllText(await kit.File("一.md"), "刚写的");
        await kit.Refresh();
        Assert.Equal("刚写的", kit.Server.All["一.md"]);
        Assert.Single(pushed);
    }

    /// <summary>太大的记住不再传；人点了现在同步，再试一次。</summary>
    [GitFact]
    public async Task 太大的点了同步再试一次()
    {
        var server = Git();
        var (kit, pushed) = await Awake(Still with { Pause = Ever, Gap = TimeSpan.Zero, Sync = TimeSpan.FromMilliseconds(50) }, server);
        var isSmall = true;
        server.Plan = ask =>
        {
            if (!FakeGit.IsPush(ask)) return null;
            lock (pushed) pushed.Add(Stopwatch.GetTimestamp());
            return isSmall ? new Fault.Status(413) : null;
        };
        File.WriteAllText(await kit.File("大.bin"), "大");
        await kit.Refresh();
        Assert.Contains("太大", (await kit.Status()).Trouble);
        await Task.Delay(500);
        Assert.Single(pushed);
        isSmall = false;
        await kit.Refresh();
        Assert.Equal((2, "大"), (pushed.Count, server.All["大.bin"]));
        Assert.Null((await kit.Status()).Trouble);
    }

    /// <summary>目录大得放不下的，等多久都一样：不一趟一趟地重新拉，人点了才再试。</summary>
    [GitFact]
    public async Task 放不下的不一直重来()
    {
        var server = Git();
        server.Commit(("一.md", "春茶", GitEntry.Plain));
        var (fetched, isHuge) = (0, false);
        var over = new Meddler(server, before: ask =>
        {
            if (!isHuge || ask.Body?.Text().Contains("deepen 1") != true) return;
            Interlocked.Increment(ref fetched);
            throw new Trouble(TroubleCode.TooLarge, "这个仓库里的文件太多");
        });
        var kit = await Connect(server, over, Still with { Pause = Ever, Gap = TimeSpan.Zero, Sync = TimeSpan.FromMilliseconds(50) });
        isHuge = true;
        server.Commit(("二.md", "黄酒", GitEntry.Plain));
        kit.Library.Start();
        await Handy.Until(async () => (await kit.Status()).Kind == TroubleCode.TooLarge);
        await Handy.Until(async () => !(await kit.Status()).IsSyncing);
        var before = fetched;
        await kit.Desk.Edit("一.md", "又写了");
        await kit.Library.Flush();
        await Task.Delay(1_000);
        Assert.Equal(before, fetched);
        Assert.Equal("这个仓库里的文件太多", (await Refuses(kit.Refresh)).Message);
        Assert.Equal(before + 1, fetched);
        isHuge = false;
        await kit.Refresh();
        Assert.Equal(("又写了", 2), (server.All["一.md"], (await kit.Library.Docs()).Count));
    }

    [GitFact]
    public async Task 两次推送隔够时间()
    {
        var gap = TimeSpan.FromMilliseconds(900);
        var (kit, pushed) = await Awake(Still with { Pause = Ever, Gap = gap });
        for (var turn = 0; turn < 3; turn++)
        {
            await kit.Desk.Edit("一.md", $"第 {turn} 遍");
            await kit.Refresh();
        }
        Assert.Equal((3, "第 2 遍"), (pushed.Count, kit.Server.All["一.md"]));
        foreach (var (one, two) in pushed.Zip(pushed.Skip(1))) Assert.True(Stopwatch.GetElapsedTime(one, two) >= gap - TimeSpan.FromMilliseconds(30), $"只隔了 {Stopwatch.GetElapsedTime(one, two)}");
    }

    /// <summary>正推着、正等着隔够时间，人又写了：不能当成已经传过。</summary>
    [GitTheory, InlineData(0), InlineData(600)]
    public async Task 推的那会儿又写了一笔(int gap)
    {
        var server = Git();
        var (kit, _) = await Awake(Still with { Pause = TimeSpan.FromMilliseconds(300), Gap = TimeSpan.FromMilliseconds(gap) }, server);
        if (gap > 0)
        {
            await kit.Desk.Edit("二.md", "先推一次");
            await kit.Refresh();
        }
        var (id, isFirst) = (await kit.Desk.Id("一.md"), Once());
        var version = (await kit.Library.Open(id)).Version;
        version = Assert.IsType<SaveResult.Written>(await kit.Library.Save(id, "第一笔", version)).Version;
        Task? writing = null;
        server.Plan = ask =>
        {
            if (gap == 0 && FakeGit.IsPush(ask) && isFirst())
            {
                writing = Task.Run(() => kit.Library.Save(id, "第一笔，又一笔", version));
                Thread.Sleep(100);
            }
            return null;
        };
        var turn = kit.Refresh();
        if (gap > 0)
        {
            await Task.Delay(200);
            Assert.False(turn.IsCompleted);
            writing = kit.Library.Save(id, "第一笔，又一笔", version);
        }
        await turn;
        await writing!;
        await Handy.Until(() => Task.FromResult(server.All["一.md"] == "第一笔，又一笔"));
        Assert.Equal("第一笔，又一笔", (await kit.Library.Open(id)).Text);
        Assert.Equal(2, (await kit.Library.Docs()).Count);
    }
}
