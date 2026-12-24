using System.Diagnostics;
using System.Text;
using Xunit;
using Dice = Markio.Tests.Text.Dice;

namespace Markio.Tests.Library;

/// <summary>文档很多的时候。平常跑四百篇，<c>MARKIO_DOCS=10000 MARKIO_TIMES=文件</c> 跑一万篇并把用时记下来。</summary>
public class SizeTests : LibraryBench
{
    private const string Letters = "春夏秋冬风花雪月山水云雨茶酒书画琴棋诗歌日记周报会议项目计划总结问题办法时间地点人物事情开始结束今天明天昨天早上晚上";
    private static readonly int? Many = int.TryParse(Environment.GetEnvironmentVariable("MARKIO_DOCS"), out var many) ? many : null;
    private readonly List<string> times = [];

    private static string Write(int at, Dice dice)
    {
        var output = new StringBuilder($"# 第 {at} 篇 {Line()[..6]}\n\n#工作/{at % 40} 见 [[第{at / 2}篇]]\n\n");
        for (var turn = 0; turn < 20; turn++) output.Append($"{Line()}，word{dice.Roll(0, 4_999)}。\n\n");
        return output.Append($"- [{(at % 3 == 0 ? " " : "x")}] {Line()}\n").ToString();

        string Line() => string.Concat(Enumerable.Range(0, dice.Roll(20, 79)).Select(_ => Letters[dice.Roll(0, Letters.Length - 1)]));
    }

    private async Task<T> Timed<T>(string what, Func<Task<T>> work)
    {
        var watch = Stopwatch.StartNew();
        var output = await work();
        times.Add($"{what}：{watch.Elapsed.TotalMilliseconds:F1} 毫秒");
        return output;
    }

    private Task Timed(string what, Func<Task> work) => Timed(what, async () =>
    {
        await work();
        return 0;
    });

    /// <summary>待办没有上限：正好、少一个、多一个都一个不漏，也不重。</summary>
    [Theory, InlineData(199), InlineData(200), InlineData(201)]
    public async Task 待办一个不漏(int count)
    {
        var desk = await Desk([.. Enumerable.Range(0, count).Select(at => ($"{at % 7}/{at}.md", $"- [ ] 第 {at} 件\n- [x] 做完的\n"))]);
        var todos = await desk.Library.Todos();
        Assert.Equal(Enumerable.Range(0, count).Select(at => $"第 {at} 件").Order(), todos.Select(todo => todo.Text).Order());
        await Complete(desk.Library, todos[^1]);
        Assert.Equal(todos.SkipLast(1).Select(todo => todo.Card.Id), (await desk.Library.Todos()).Select(todo => todo.Card.Id).OrderBy(id => todos.ToList().FindIndex(todo => todo.Card.Id == id)));
    }

    /// <summary>打开最后那一篇，只改方括号里那一个字。</summary>
    private static async Task Complete(FileLibrary library, Todo todo)
    {
        var opened = await library.Open(todo.Card.Id);
        Assert.Equal("[ ]", opened.Text.Substring(todo.Mark - 1, 3));
        Assert.IsType<SaveResult.Written>(await library.Save(todo.Card.Id, $"{opened.Text[..todo.Mark]}x{opened.Text[(todo.Mark + 1)..]}", opened.Version));
    }

    [Fact]
    public async Task 很多篇也查得快()
    {
        var (home, folder, dice, count) = (Scratch(), Scratch(), new Dice(7), Many ?? 400);
        for (var at = 0; at < count; at++) folder.Put(Write(at, dice), $"{at % 50}/第{at}篇.md");
        folder.Put("独一无二的饕餮", "0/特别.md");
        var library = Library(home);
        var place = (await library.AddFolder(folder.Root)).Id;
        await Timed($"第一遍 {count} 篇", () => library.Refresh(place));
        await Timed("再看一遍", () => library.Refresh(place));
        Assert.Equal(count + 1, (await Timed("列表", library.Docs)).Count);
        foreach (var query in (string[])["饕", "饕餮", "茶", "日记", "春 夏 秋", "word12", "第"])
        {
            var best = TimeSpan.MaxValue;
            // 别的测试同时在抢处理器，超了就再量两次，取最快的。
            for (var turn = 0; turn < 3 && best > TimeSpan.FromMilliseconds(500); turn++)
            {
                var watch = Stopwatch.StartNew();
                Assert.NotEmpty(await library.Search(query));
                if (watch.Elapsed < best) best = watch.Elapsed;
            }
            times.Add($"搜“{query}”：{best.TotalMilliseconds:F1} 毫秒");
            if (Many is null) Assert.True(best < TimeSpan.FromMilliseconds(500), $"{query} 用了 {best}");
        }
        // 问一句话要给每一段打分，比找几个字慢；一万篇也得等得起。
        foreach (var question in (string[])["日记和周报怎么安排？", "饕餮是什么", "word12 出现在哪一天的会议里？", "茶"])
        {
            var best = TimeSpan.MaxValue;
            for (var turn = 0; turn < 3 && best > TimeSpan.FromMilliseconds(500); turn++)
            {
                var watch = Stopwatch.StartNew();
                Assert.True((await library.Ask(question)).Found.Count > 0, question);
                if (watch.Elapsed < best) best = watch.Elapsed;
            }
            times.Add($"问“{question}”：{best.TotalMilliseconds:F1} 毫秒");
            if (Many is null) Assert.True(best < TimeSpan.FromMilliseconds(500), $"{question} 用了 {best}");
        }
        Assert.Equal(count, (await Timed("标签", library.Tags))[0].Count);
        var todos = await Timed("待办", () => library.Todos());
        Assert.Equal(((count + 2) / 3, (count + 2) / 3), (todos.Count, todos.Select(todo => todo.Card.Id).Distinct().Count()));
        await Timed("勾掉最后一个", () => Complete(library, todos[^1]));
        var left = await library.Todos();
        Assert.Equal((todos.Count - 1, false), (left.Count, left.Any(todo => todo.Card.Id == todos[^1].Card.Id)));
        var one = (await library.Docs()).Single(card => card.Path == "1/第1篇.md").Id;
        Assert.Equal(2, (await Timed("反向链接", () => library.Backlinks(one))).Count);
        var opened = await Timed("打开", () => library.Open(one));
        await Timed("存", () => library.Save(one, opened.Text + "又写一句", opened.Version));
        Assert.Equal(2, await Timed("改名", () => library.Move(one, "1/改过.md")));
        await library.DisposeAsync();

        // 正在看磁盘的时候照样开得了。
        library = Library(home);
        await Timed("重新打开后的列表", library.Docs);
        for (var at = 0; at < count; at += 2) folder.Put(Write(at, dice), $"{at % 50}/第{at}篇.md");
        var busy = library.Refresh(place);
        await Task.Delay(100);
        await Timed("重读一半的时候打开", () => library.Open(one));
        await Timed("重读一半的时候搜", () => library.Search("茶"));
        await busy;
        if (Environment.GetEnvironmentVariable("MARKIO_TIMES") is { } file) await File.WriteAllLinesAsync(file, times);
    }
}
