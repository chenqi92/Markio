using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Markio.Tests.Library;

/// <summary>文件多的时候，设置和同步记录不拖慢没有变化的那一趟。时间印出来看，界限放得很宽，机器忙的时候也过得了。</summary>
public class HabitSpeedTests(ITestOutputHelper output) : HabitBench
{
    /// <summary>两万篇、四百个文件夹，勾掉几夹、写了十条不要的、还有几百个附件没取。</summary>
    [Fact]
    public async Task 两万篇的时候没有变化的一趟()
    {
        var server = new FakeS3(new() { Page = 1_000 });
        var one = Rig(server);
        for (var at = 0; at < 20_000; at++) server.Put($"第 {at} 篇\n", $"第 {at % 20} 夹/第 {at % 400} 小夹/{at}.{(at % 40 == 0 ? "png" : "md")}");
        await Turn("头一次，都管", new Habits { Attachments = Attaching.Asked });
        var plain = await Turn("没有变化，都管", new Habits { Attachments = Attaching.Asked });
        Assert.Equal(500, one.Laters().Count);
        var rules = string.Concat(Enumerable.Range(0, 8).Select(at => $"没有的 {at}/\n")) + "第 3 小夹/\n*.tmp\n";
        var habits = Without("第 1 夹", "第 2 夹/第 2 小夹", "第 5 夹") with { Attachments = Attaching.Asked, Ignored = rules };
        await Turn("刚换上设置", habits);
        var ruled = await Turn("没有变化，有设置", habits);
        Assert.InRange(ruled, 0, plain * 4 + 2_000);
        Assert.Equal((20, 0), (server.Requests.Count, server.Requests.Count(ask => !server.IsList(ask))));

        async Task<long> Turn(string what, Habits now)
        {
            one.Habits = now;
            server.ForgetRequests();
            var watch = Stopwatch.StartNew();
            await one.Sync();
            output.WriteLine($"{what}：{watch.ElapsedMilliseconds} 毫秒，{server.Requests.Count} 次请求");
            return watch.ElapsedMilliseconds;
        }
    }

    /// <summary>两千篇头一次取，记不记同步记录差多少。</summary>
    [Fact]
    public async Task 记同步记录差多少()
    {
        var server = new FakeS3(new() { Page = 1_000 });
        for (var at = 0; at < 2_000; at++) server.Put(Handy.Lines(at, at + 20), $"第 {at % 40} 夹/{at}.md");
        for (var turn = 0; turn < 3; turn++)
        {
            foreach (var isLogged in (bool[])[true, false])
            {
                var (disk, books) = (Scratch(), Scratch());
                using var ledger = new Ledger(books.File("同步.sqlite"));
                var engine = new Engine(new Folder(disk.Root), server.Over(server), ledger, "书房") { Journal = isLogged ? new Journal(ledger, () => DateTimeOffset.UtcNow, () => ["小陈"]) : null };
                var (watch, commits) = (Stopwatch.StartNew(), ledger.Commits);
                await engine.Run();
                output.WriteLine($"{(isLogged ? "记" : "不记")}：{watch.ElapsedMilliseconds} 毫秒，落盘 {ledger.Commits - commits} 次");
                Assert.Equal(isLogged ? 2_000 : 0, ledger.Passes(1).Sum(pass => pass.Taken));
            }
        }
    }
}
