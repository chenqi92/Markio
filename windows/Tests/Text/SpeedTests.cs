using System.Diagnostics;
using Markio.Text;
using Xunit;
using Xunit.Abstractions;

namespace Markio.Tests.Text;

/// <summary>打一个字要多久。平时不跑，要看数时：<c>MEASURE=1 dotnet test -c Release --filter 耗时 --logger "console;verbosity=detailed"</c>。</summary>
public class SpeedTests(ITestOutputHelper output)
{
    private const string Page = "# 第一章\n\n同一包茶，换一壶水就是**另一杯**。能控制的只有三样：[水质](水质.md)、水温、时间。茶之为饮，发乎神农氏，闻于鲁周公。[[茶经]]里说 #读书/唐代 的水，==山水上==。\n\n"
        + "- 绿茶\n- 白茶，九十度\n  - [ ] 买\n\n> 引用一句，`代码`\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n";
    private const string Plain = "茶之为饮，发乎神农氏，闻于鲁周公。齐有晏婴，汉有扬雄、司马相如，吴有韦曜。";

    [SkippableByEnvironment("MEASURE")]
    public void 耗时()
    {
        Report("热身", Page.Repeat(60));
        foreach (var times in (int[])[1, 60, 580]) Report("常见的一篇", Page.Repeat(times));
        Report("一段到底", Plain.Repeat(97_000 / Plain.Length), 50);
        Report("一个大列表", "- 茶之为饮，**发乎**神农氏\n".Repeat(97_000 / 17), 50);
        Report("一段代码", "```\n" + "let a = 1\n".Repeat(9_700) + "```\n", 50);
        Report("一个大引用", "> 茶之为饮，发乎神农氏\n>\n".Repeat(97_000 / 16), 50);
        Report("一个大表格", "| a | b |\n|---|---|\n" + "| 茶之为饮 | 发乎神农氏 |\n".Repeat(97_000 / 17), 50);
        Report("正文一行一段", (Plain + "\n\n").Repeat(97_000 / Plain.Length));
    }

    private void Report(string name, string text, int times = 200)
    {
        var clock = Stopwatch.StartNew();
        var draft = new Draft(text);
        draft.Paint(0, Span.At(0));
        var opened = clock.Elapsed;
        clock.Restart();
        Analysis.Analyze(text);
        output.WriteLine($"{name} {text.Length} 字：打开 {opened.TotalMilliseconds:F2} ms，分析 {clock.Elapsed.TotalMilliseconds:F2} ms");
        foreach (var (place, ratio) in ((string, double)[])[("头", 0.02), ("中", 0.5), ("尾", 0.98)])
        {
            var at = (int)(draft.Text.Length * ratio);
            var (ticket, spent) = (draft.Paint(0, Span.At(at)).Ticket, new double[times]);
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            for (var round = 0; round < times; round++)
            {
                clock.Restart();
                draft.Edit(Span.At(at), "字");
                ticket = draft.Paint(ticket, Span.At(++at)).Ticket;
                spent[round] = clock.Elapsed.TotalMilliseconds;
            }
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Array.Sort(spent);
            output.WriteLine($"    {place}：中位 {spent[times / 2]:F3} ms，最慢 {spent[^1]:F2} ms，每次分配 {bytes / times / 1024} KB");
        }
    }

    /// <summary>设了这个环境变量才跑。</summary>
    [AttributeUsage(AttributeTargets.Method)]
    private sealed class SkippableByEnvironmentAttribute : FactAttribute
    {
        public SkippableByEnvironmentAttribute(string name) => Skip = Environment.GetEnvironmentVariable(name) is null ? $"要设 {name}=1 才跑" : null;
    }
}
