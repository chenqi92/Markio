#if !DEBUG
using System.Diagnostics;
using Markio.Text;
using Xunit;
using Xunit.Abstractions;

namespace Markio.Tests.Text;

/// <summary>大文件多快。界限是约定里写的 3 倍；约定里没有写的，只看有没有慢得离谱。只在优化过的那一种里跑。</summary>
[Collection("量时间")]
public class BigTests(ITestOutputHelper output)
{
    /// <summary>20 MB，每行都不一样，先后是乱的。</summary>
    internal static readonly string Log = string.Concat(Enumerable.Range(0, 210_000).Select(line =>
    {
        var id = line * 7919L % 210_000 + 100_000;
        return $"2026-12-23 {id % 14 + 10}:15:36.{id % 900 + 100} INFO  worker-{id % 9} request id={id} path=/api/items status=200 took={id % 90 + 10}ms\n";
    }));

    private static readonly string Page = "## 一节\n\n一段**字**，里面有[链接](a.md)。\n\n- 甲\n- 乙\n\n".Repeat(15_000);

    internal static void Most(ITestOutputHelper output, int times, double limit, string name, Action<int> work)
    {
        var (spent, clock) = (new double[times], new Stopwatch());
        for (var turn = 0; turn < times; turn++)
        {
            clock.Restart();
            work(turn);
            spent[turn] = clock.Elapsed.TotalMilliseconds;
        }
        Array.Sort(spent);
        output.WriteLine($"{name}：中位 {spent[times / 2]:F2} ms，p95 {spent[Math.Min(times - 1, times * 95 / 100)]:F2} ms，最慢 {spent[^1]:F2} ms");
        Assert.True(spent[times / 2] < limit, $"{name} {spent[times / 2]:F1} ms");
    }

    private void Most(int times, double limit, string name, Action<int> work) => Most(output, times, limit, name, work);

    [Fact]
    public void 打开和按键()
    {
        Most(3, 3000, "20 MB 打开", _ => new Draft(Log, isPlain: true));
        Most(5, 150, "20 MB 数行", _ => new LineIndex(Log));
        var draft = new Draft(Log, isPlain: true);
        _ = draft.Lines;
        foreach (var at in (int[])[5, Log.Length / 2, Log.Length - 5])
        {
            Most(60, 48, $"20 MB 里 {at} 处按一个键", turn =>
            {
                draft.Edit(Span.At(at + turn), "x");
                _ = draft.Lines.LineAt(at);
                SourceInk.Runs(draft, new Span(at - 2000, at + 2000), "log");
            });
        }
        Most(5, 300, "20 MB 取一次整篇", turn =>
        {
            draft.Edit(Span.At(turn), "x");
            _ = draft.Text;
        });
    }

    [Fact]
    public void 一行十万字()
    {
        var line = "字ab, ".Repeat(20_000);
        var draft = new Draft($"头\n{line}\n尾", isPlain: true);
        foreach (var (name, at) in ((string, int)[])[("开头", 2), ("中间", 50_000), ("末尾", 100_001)])
        {
            var carets = Carets.At(at);
            Most(60, 48, $"十万字的一行，{name}打一个字", _ => draft.Act(new CaretAction.Type("("), ref carets));
            Most(20, 48, $"十万字的一行，{name}上下走", _ => draft.Act(new CaretAction.Move(CaretStep.Down), ref carets));
        }
    }

    [Fact]
    public void 一千个光标打字()
    {
        foreach (var (name, draft) in ((string, Draft)[])[("20 MB 日志", new Draft(Log, isPlain: true)), ("1 MB 日志", new Draft(Log[..1_000_000], isPlain: true)), ("1 MB Markdown", new Draft(Page))])
        {
            var lines = draft.Lines;
            var carets = new Carets(Enumerable.Range(0, 1000).Select(at => Span.At(lines.Start(at * (lines.Count / 1000)))));
            Most(20, 150, $"{name}，1000 个光标打一个字", _ => draft.Act(new CaretAction.Type("x"), ref carets));
            Assert.Equal(1000, carets.All.Count);
        }
    }

    [Fact]
    public void 一兆的Markdown()
    {
        Most(3, 600, "1 MB Markdown 打开", _ => new Draft(Page).Paint(0, Span.At(0), new Span(0, 4000)));
        var draft = new Draft(Page);
        var (middle, ticket) = (draft.Length / 2, draft.Paint(0, Span.At(draft.Length / 2), new Span(0, 4000)).Ticket);
        Most(60, 48, "1 MB Markdown 按一个键", turn =>
        {
            draft.Edit(Span.At(middle + turn), "x");
            ticket = draft.Paint(ticket, Span.At(middle + turn + 1)).Ticket;
        });
    }

    [Fact]
    public void 整篇做一件事()
    {
        var lines = new LineIndex(Log);
        foreach (var language in (string[])["cs", "md"]) Most(3, 2000, $"20 MB 折叠 {language}", _ => Folding.All(Log, lines, language));
        foreach (var tool in Enum.GetValues<LineTool>()) Most(1, 10_000, $"20 MB {tool}", _ => tool.Change(Log, [Span.At(0)], "cs"));
        var names = Enumerable.Range(0, 50_000).Select(at => $"第{at * 7919L % 50_000}节 茶叶.md").ToList();
        Most(3, 900, "5 万个名字排先后", _ => Natural.Sorted(names, it => it));
        var draft = new Draft(Log, isPlain: true);
        Most(1, 10_000, "20 MB 每一行都换", _ => draft.Replace(Log.Replace("INFO", "DEBUG")));
    }

    [Theory]
    [InlineData("error"), InlineData("Status=200 took=13"), InlineData("10:15:37"), InlineData("茶"), InlineData("2026")]
    public void 找(string words)
    {
        var wide = "同一包茶，换一壶水就是另一杯。The Quick brown fox.\n".Repeat(210_000);
        foreach (var (name, text) in ((string, string)[])[("日志", Log), ("中文", wide)])
        {
            foreach (var isCase in (bool[])[true, false]) Most(1, 900, $"{name}里找 {words}，{(isCase ? "分" : "不分")}大小写", _ => new Finder(new Query(words, IsCaseSensitive: isCase)).All(text));
            Most(1, 5000, $"{name}里照正则找 {words}", _ => new Finder(new Query(words, IsRegex: true)).All(text));
        }
        Most(1, 5000, "日志里照正则找 took=(\\d+)ms$", _ => new Finder(new Query("took=(\\d+)ms$", IsRegex: true)).All(Log));
    }
}

/// <summary>量时间的不和别的一起跑。</summary>
[CollectionDefinition("量时间", DisableParallelization = true)]
public class Alone;
#endif
