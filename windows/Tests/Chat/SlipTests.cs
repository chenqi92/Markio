using System.Diagnostics;
using System.Text;
using Markio.Chat;
using Markio.Tests.Library;
using Markio.Tests.Writing;
using Markio.Text;
using Markio.Writing;
using Xunit;
using Xunit.Abstractions;

namespace Markio.Tests.Chat;

/// <summary>回答一边来一边排：排出来的和一次排好的一样，前面排好的不重排，两万字也不卡。</summary>
public class SlipTests(ITestOutputHelper output) : DesktopBench
{
    private const string Answer = """
        ## 先看水温

        龙井用 **八十度** 的水，见 [\[1\]](markio-cite:1)。岩茶要 `一百度`。

        - 盖碗
        - 紫砂壶，$V=\pi r^2 h$

        | 茶 | 水温 |
        | --- | --- |
        | 龙井 | 80 |
        | 岩茶 | 100 |

        ```python
        print("好")
        ```

        > 其次才是壶。

        """;

    private Task<(AppModel Model, Desk Desk)> Ready() => Ready([]);

    private async Task<(AppModel Model, Desk Desk)> Ready((string, string)[] files)
    {
        var desk = await Desk(files);
        var model = new AppModel(desk.Library, new Memory()) { IsDesk = true };
        await model.Refresh();
        await model.ShowTrees();
        return (model, desk);
    }

    private static Editor Slip(AppModel model, string text = "", bool isGrowing = true) => new(model, text, Skins.Page() with { IsSlip = true }, new EvenRuler(), isGrowing);

    private static List<string> Looks(Editor editor) => [.. editor.Sheet.Rows.Select(row => $"{row.Start} {row.Length} {row.Look.Kind} {row.Look.Height} {row.Look.SpaceAbove} {row.Look.SpaceBelow} {row.Look.Block} {row.Look.IsFirst} {row.Look.IsLast} {string.Join('|', row.Look.Runs)}")];

    [Theory, InlineData(1), InlineData(3), InlineData(17)]
    public void 一截一截来的_和一次排好的一样(int step) => Loop.Run(async () =>
    {
        var (model, _) = await Ready();
        var editor = Slip(model);
        editor.Attach(new Paper(editor));
        for (var at = 0; at < Answer.Length; at += step) editor.Tell(Answer[..Math.Min(Answer.Length, at + step)], true);
        editor.Tell(Answer, false);
        var whole = Slip(model, Answer, false);
        whole.Attach(new Paper(whole));
        Assert.Equal(Answer, ((Paper)Surface(editor)).Text);
        Assert.Equal(Looks(whole), Looks(editor));
        // 不能写，也不在开着的里面。
        Assert.True(editor.IsLocked);
        editor.Insert("甲");
        Assert.Equal(Answer, editor.Draft.Text);
        Assert.DoesNotContain(editor, model.Editors);
        editor.Tear();
        editor.Tell("别的", false);
    });

    private static ISurface Surface(Editor editor) => (ISurface)typeof(Editor).GetField("surface", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(editor)!;

    [Fact]
    public void 前面排好的不重排() => Loop.Run(async () =>
    {
        var (model, _) = await Ready();
        var editor = Slip(model, Answer + "末一段");
        var paper = new Paper(editor);
        editor.Attach(paper);
        paper.Dressed.Clear();
        editor.Tell(Answer + "末一段又多了几个字", true);
        Assert.True(paper.Dressed.Count <= 2, string.Join(' ', paper.Dressed));
        Assert.All(paper.Dressed, row => Assert.True(row >= editor.Sheet.Rows.Count - 2));
    });

    /// <summary>一次舀二十来个字，两万字排完一共舀多少回，最慢的一回要多久。</summary>
    [Fact]
    public void 两万字一直往后接_每一回都很快() => Loop.Run(async () =>
    {
        var (model, _) = await Ready();
        var text = new StringBuilder();
        while (text.Length < 20_000) text.Append(Answer).Append('\n');
        var all = text.ToString();
        var editor = Slip(model);
        editor.Attach(new Paper(editor));
        var (slow, late) = (new List<double>(), new List<double>());
        for (var at = 0; at < all.Length; at += 24)
        {
            var from = Stopwatch.GetTimestamp();
            editor.Tell(Citing.Shown(all[..Math.Min(all.Length, at + 24)], [1], isGrowing: true), true);
            var spent = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
            (at < 4000 ? slow : late).Add(spent);
        }
        late.Sort();
        output.WriteLine($"{all.Length} 字，{late.Count} 回，中间 {late[late.Count / 2]:0.00} 毫秒，九成九 {late[late.Count * 99 / 100]:0.00} 毫秒，最慢 {late[^1]:0.00} 毫秒");
        Assert.True(late[late.Count * 95 / 100] < 16, $"{late[late.Count * 95 / 100]:0.0} 毫秒");
    });

    [Fact]
    public void 长回答裁成几张_接起来一字不差_裁过的不再变()
    {
        var one = "# 第 N 节\n\n龙井用八十度的水。\n\n1. 一\n\n2. 二\n\n   接着二\n\n```\n# 不是标题\n\n还在里面\n```\n\n> 引用\n\n| 甲 | 乙 |\n| --- | --- |\n| 1 | 2 |\n\n平常的一段，写得长一点，好凑够字数。\n\n";
        var text = string.Concat(Enumerable.Range(1, 60).Select(at => one.Replace("N", $"{at}")));
        var all = Leaves.Of(text);
        Assert.Equal(text, string.Concat(all));
        Assert.InRange(all.Count, 4, 8);
        Assert.All(all, leaf => Assert.StartsWith("# 第", leaf));
        // 没有标题的也裁得开，只在平常的一段前面。
        var plain = Leaves.Of(string.Concat(Enumerable.Repeat("- 一条\n- 两条\n\n平常的一段，写得长一点。\n\n", 300)));
        Assert.True(plain.Count > 2 && plain.Skip(1).All(leaf => leaf.StartsWith("平常", StringComparison.Ordinal)));
        // 一整块代码再长也不裁。
        Assert.Single(Leaves.Of("```\n" + string.Concat(Enumerable.Repeat("# 注释\n\n", 900)) + "```\n"));
        IReadOnlyList<string> last = [];
        for (var end = 0; end <= text.Length; end += 97)
        {
            var now = Leaves.Of(text[..end]);
            Assert.True(now.Count >= last.Count);
            for (var at = 0; at < last.Count - 1; at++) Assert.Equal(last[at], now[at]);
            last = now;
        }
    }

    [Fact]
    public void 界面摆得慢_就隔久一点再摆_一个字也不少() => Loop.Run(async () =>
    {
        async IAsyncEnumerable<Heard> Flow()
        {
            for (var at = 0; at < 200; at++)
            {
                await Task.Delay(4);
                yield return new Heard.Text("字");
            }
            yield return new Heard.End(EndKind.Done);
        }
        var (pot, clock, busy, last) = (new Pot(), Stopwatch.StartNew(), 0L, "");
        await pot.Fill(Flow(), now =>
        {
            var from = clock.ElapsedMilliseconds;
            Thread.Sleep(50);
            last = now.Text;
            busy += clock.ElapsedMilliseconds - from;
        }, default);
        Assert.Equal((200, EndKind.Done), (last.Length, pot.End.Kind));
        Assert.True(busy < clock.ElapsedMilliseconds * 0.55, $"{busy} / {clock.ElapsedMilliseconds}");
    });

    [Fact]
    public void 屏幕上选出来的一段_编号换回去()
    {
        Assert.Equal("见<1>，还有<12>。", Citing.Back($"见[\\[1\\]]({Citing.Scheme}1)，还有[\\[12\\]]({Citing.Scheme}12)。", number => $"<{number}>"));
        // 选到一半的、平常的链接不动。
        Assert.Equal("[\\[1\\]](markio-ci", Citing.Back("[\\[1\\]](markio-ci", _ => "?"));
        Assert.Equal("[\\[甲\\]](a) [乙](b)", Citing.Back("[\\[甲\\]](a) [乙](b)", _ => "?"));
    }

    [Fact]
    public void 搜索框里打的像问句_上面摆两三段原文() => Loop.Run(async () =>
    {
        var (model, _) = await Ready([("茶.md", "# 茶\n\n## 水温\n\n龙井用八十度的水。\n"), ("路.md", "# 路\n\n从东门进，左转。\n")]);
        var sweep = model.Side.Sweep;
        sweep.Query = new Query("龙井用多少度的水？");
        await sweep.Look();
        Assert.Equal(["茶"], sweep.Quotes.Select(one => one.Card.Name));
        Assert.Equal(("水温", "龙井用八十度的水。"), (sweep.Quotes[0].Section, sweep.Quotes[0].Quote));
        // 打的是词，不用摆；没写过的也不摆。
        sweep.Query = new Query("龙井");
        await sweep.Look();
        Assert.Empty(sweep.Quotes);
        Assert.Equal(1, sweep.Count);
        sweep.Query = new Query("护照什么时候到期？");
        await sweep.Look();
        Assert.Empty(sweep.Quotes);
    });
}
