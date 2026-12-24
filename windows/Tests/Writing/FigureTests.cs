using Markio.Design;
using Markio.Text;
using Markio.Writing;
using Xunit;
using Block = Markio.Writing.Block;

namespace Markio.Tests.Writing;

/// <summary>代码的颜色、公式、图表在排好的那一面里。</summary>
public class FigureTests : DesktopBench
{
    /// <summary>照吩咐画的替身：叫它交，它才交。</summary>
    private sealed class Artist : IDiagramArtist
    {
        public List<string> Asked { get; } = [];
        public int Restarts { get; private set; }
        public Func<string, Task<DiagramDrawing?>> Answer { get; set; } = source => Task.FromResult<DiagramDrawing?>(Drawn(source));

        public static DiagramDrawing Drawn(string source) => new(200, 100, $"<svg xmlns=\"http://www.w3.org/2000/svg\"><title>{System.Net.WebUtility.HtmlEncode(source)}</title></svg>", "<svg/>", [1], [2]);

        public Task<DiagramDrawing?> Draw(string source, string look, string lookDark, CancellationToken cancel)
        {
            Asked.Add(source);
            return Answer(source);
        }

        public void Restart() => Restarts++;
    }

    /// <summary>自己拨的钟。</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task Settle()
    {
        for (var turn = 0; turn < 20; turn++) await Task.Yield();
    }

    private static int At(Open open, string words) => open.Paper.Text.IndexOf(words, StringComparison.Ordinal);

    [Fact]
    public void 代码块里照语言上色() => Writing("```js\nlet a = 1; // 注\n```\n\n尾", open =>
    {
        open.Paper.Choose(At(open, "尾"));
        var look = open.Paper.Look(At(open, "let"));
        Assert.Equal(Block.Code.It, look.Block);
        var page = open.Editor.Page;
        Assert.Equal([(new Span(0, 3), page[Use.K1]), (new Span(8, 9), page[Use.K4]), (new Span(11, 15), page[Use.K5])], look.Runs.Select(it => (it.Range, it.Look.Ink)));
    });

    [Fact]
    public void 行里的公式收着时撑出正好的宽度_光标碰到就露出原文() => Writing("设 $x^2$ 为\n\n尾", open =>
    {
        open.Paper.Choose(At(open, "尾"));
        var look = open.Paper.Look(0);
        var sum = Assert.Single(look.Maths);
        Assert.Equal((2, "x^2"), (sum.Place, sum.Source));
        // 头一个字小得看不见，后面空出公式那么宽；其余的收着。
        var holder = look.Runs.Single(it => it.Range == new Span(2, 3)).Look;
        Assert.True(holder is { IsHidden: false, Size: < 3 } && Math.Abs(holder.Spacing + holder.Size * 0.6 - sum.Width) < 0.01);
        Assert.Equal(["x^2$"], open.Paper.Hidden());
        open.Paper.Choose(3);
        look = open.Paper.Look(0);
        Assert.Empty(look.Maths);
        Assert.Empty(open.Paper.Hidden());
        open.Paper.Choose(At(open, "尾"));
        Assert.Single(open.Paper.Look(0).Maths);
        // 行里没有高的，这一行就不长高；有就长高，字还站在同一条线上。
        Assert.Equal(open.Editor.Page.LineHeight, open.Paper.Look(0).Height);
    });

    [Fact]
    public void 高的公式把那一行撑高() => Writing("设 $\\frac{\\frac{a}{b}}{\\frac{c}{d}}$ 为\n\n尾", open =>
    {
        open.Paper.Choose(At(open, "尾"));
        var look = open.Paper.Look(0);
        var sum = Assert.Single(look.Maths);
        Assert.True(look.Height > open.Editor.Page.LineHeight);
        Assert.True(look.Baseline >= sum.Rise && look.Height - look.Baseline >= sum.Drop);
        // 横线纸上还是占整数行。
        open.Editor.Use(Skins.Page(Skins.All.First(it => it.Skin.Slot.Surface == "ruled").Skin.Id));
        look = open.Paper.Look(0);
        Assert.Equal(0, look.Height % open.Editor.Page.LineHeight, 6);
    });

    [Fact]
    public void 成块的公式画在头一行上_光标进去露出原文底下是样子() => Writing("上\n\n$$\na\n+ b\n$$\n\n尾", open =>
    {
        open.Paper.Choose(At(open, "尾"));
        var first = open.Paper.Look(At(open, "$$"));
        var figure = Assert.IsType<Figure>(first.Figure);
        Assert.IsType<Sight.Formula>(figure.Sight);
        Assert.False(figure.IsPreview);
        var others = (string[])["a\n", "+ b"];
        Assert.All(others, words => Assert.True(open.Paper.Look(At(open, words)) is { Height: 1, IsFolded: true, Figure: null, Block: null }));
        // 收着的四行自己占的，从图上面空着的里头扣掉了。
        Assert.InRange(first.Above + 4 - figure.Height, 0, open.Editor.Page.Size);
        open.Paper.Choose(At(open, "+ b"));
        Assert.True(open.Paper.Look(At(open, "$$")) is { IsFolded: false, Figure: null, Block: Block.Code });
        var last = open.Paper.Look(open.Paper.Text.LastIndexOf("$$", StringComparison.Ordinal));
        Assert.True(last is { Figure.IsPreview: true } && last.Below > last.Figure.Height);
        Assert.Empty(open.Paper.Hidden());
    });

    [Fact]
    public void 边写边坏的公式照原文放着_不丢字() => Writing("$$\n\\frac{a}{b}\n$$", open =>
    {
        open.Paper.Choose(At(open, "}\n"));
        for (var time = 0; time < 6; time++) open.Paper.Erase();
        Assert.Equal(PaintKind.Math.It, open.Paper.Look(5).Kind);
        for (var time = 0; time < 6; time++) open.Editor.Undo();
        Assert.Equal("$$\n\\frac{a}{b}\n$$", open.Paper.Text);
        Assert.IsType<PaintKind.Drawing>(open.Paper.Look(5).Kind);
    });

    [Fact]
    public void 表格里的公式_放得下的撑开_放不下的自己折行()
    {
        Writing("| 甲 | 乙 |\n|---|---|\n| $x^2$ | 平方 |\n\n尾", open =>
        {
            open.Paper.Choose(At(open, "尾"));
            var look = open.Paper.Look(At(open, "$x"));
            Assert.False(look.IsWrapped);
            Assert.Equal(2, Assert.Single(look.Maths).Place);
        });
        var text = $"| 甲 | 乙 |\n|---|---|\n| {string.Concat(Enumerable.Repeat("很长的一格", 12))} $\\frac{{\\frac{{a}}{{b}}}}{{c}}$ 尾巴 | {string.Concat(Enumerable.Repeat("另一格也长", 12))} |\n\n尾";
        Writing(text, open =>
        {
            open.Paper.Choose(text.Length);
            var look = open.Paper.Look(At(open, "很长"));
            Assert.True(look.IsWrapped && look.Maths.Count == 0);
            var cell = look.Cells[0];
            var flow = CellFlow.Of(cell, new EvenRuler(), cell.Width, open.Editor.Page.CellLine);
            Assert.True(flow.Lines > 1 && flow.Line > open.Editor.Page.CellLine);
            Assert.Single(flow.Pieces, it => it.Sum is not null);
            // 看得见的字一个不少，也不出这一格。
            Assert.Equal(cell.Words.Replace(" ", "").Replace("$\\frac{\\frac{a}{b}}{c}$", "$"), string.Concat(flow.Pieces.Select(it => cell.Words[it.Range.Start..it.Range.End])).Replace(" ", ""));
            Assert.All(flow.Pieces, it => Assert.InRange(it.Left, 0, cell.Width));
            Assert.True(look.Above >= flow.Height);
        });
    }

    // 图表

    private const string Chart = "上\n\n```mermaid\ngraph TD\nA-->B\n```\n\n尾";

    private static Diagrams Give(Open open, Artist artist, TimeProvider? clock = null)
    {
        var diagrams = open.Model.Diagrams = new Diagrams(artist, clock);
        open.Paper.Choose(open.Paper.Text.Length);
        open.Editor.Use(Skins.Page(room: 700));
        return diagrams;
    }

    [Fact]
    public void 没有画图的就照代码放着() => Writing(Chart, open =>
    {
        open.Paper.Choose(open.Paper.Text.Length);
        Assert.Equal(PaintKind.Fence.It, open.Paper.Look(3).Kind);
        Assert.True(open.Paper.Look(At(open, "graph")) is { Kind: PaintKind.Code, IsFolded: false });
        Assert.Empty(open.Paper.Hidden());
    });

    [Fact]
    public void 图表先占地方_画好了换上去_光标进去露出原文() => Writing(Chart, async open =>
    {
        var (artist, answer) = (new Artist(), new TaskCompletionSource<DiagramDrawing?>());
        artist.Answer = _ => answer.Task;
        Give(open, artist);
        Assert.IsType<Sight.Waiting>(open.Paper.Look(3).Figure!.Sight);
        await Settle();
        open.Paper.Dressed.Clear();
        answer.SetResult(Artist.Drawn("甲"));
        await Settle();
        Assert.Equal((200, 100), (open.Paper.Look(3).Figure!.Width, open.Paper.Look(3).Figure!.Height));
        Assert.NotEmpty(open.Paper.Dressed);
        Assert.Equal(["graph TD\nA-->B"], artist.Asked);
        open.Paper.Choose(At(open, "A--"));
        Assert.True(open.Paper.Look(open.Paper.Text.LastIndexOf("```", StringComparison.Ordinal)).Figure is { IsPreview: true, Sight: Sight.Diagram });
        // 接着写，新的没画好以前，底下还是上一回的样子，不闪。
        artist.Answer = _ => new TaskCompletionSource<DiagramDrawing?>().Task;
        open.Paper.Choose(At(open, "B\n") + 1);
        open.Paper.Put("C");
        Assert.True(open.Paper.Look(open.Paper.Text.LastIndexOf("```", StringComparison.Ordinal)).Figure is { Sight: Sight.Diagram });
    });

    [Fact]
    public void 写得不对的照代码放着() => Writing(Chart, async open =>
    {
        var artist = new Artist { Answer = _ => Task.FromResult<DiagramDrawing?>(null) };
        Give(open, artist);
        await Settle();
        Assert.True(open.Paper.Look(At(open, "graph")) is { Kind: PaintKind.Code, IsFolded: false, Block: Block.Code });
        Assert.Empty(open.Paper.Hidden());
        Assert.Single(artist.Asked);
        Assert.Equal(0, artist.Restarts);
    });

    [Fact]
    public void 卡住了换一个再试一次_还不行过一分钟再说() => Writing(Chart, async open =>
    {
        var (artist, clock) = (new Artist { Answer = _ => throw new InvalidOperationException("收走了") }, new Clock());
        var diagrams = Give(open, artist, clock);
        await Settle();
        Assert.Equal(2, artist.Asked.Count);
        Assert.Equal(2, artist.Restarts);
        Assert.Equal(PaintKind.Code.It, open.Paper.Look(At(open, "graph")).Kind);
        artist.Answer = source => Task.FromResult<DiagramDrawing?>(Artist.Drawn(source));
        Assert.IsType<DiagramState.Broken>(diagrams.State("graph TD\nA-->B", open.Editor.Page.Skin, open.Editor.Page.Size, false, () => { }));
        clock.Now += Diagrams.Rest;
        Assert.NotNull(await diagrams.Picture("graph TD\nA-->B", open.Editor.Page.Skin, open.Editor.Page.Size));
    });

    [Fact]
    public void 没装那个部件_一次就知道_不再去试() => Writing(Chart + "\n\n```mermaid\npie\n```\n\n尾", async open =>
    {
        var artist = new Artist { Answer = _ => throw new DiagramsMissing() };
        Give(open, artist);
        await Settle();
        Assert.Single(artist.Asked);
        Assert.All((string[])["graph", "pie"], words => Assert.Equal(PaintKind.Code.It, open.Paper.Look(At(open, words)).Kind));
    });

    [Fact]
    public void 拼着字的时候不换_拼完再换() => Writing(Chart, async open =>
    {
        var (artist, answer) = (new Artist(), new TaskCompletionSource<DiagramDrawing?>());
        artist.Answer = _ => answer.Task;
        Give(open, artist);
        await Settle();
        open.Paper.Compose("ni");
        open.Paper.Dressed.Clear();
        answer.SetResult(Artist.Drawn("甲"));
        await Settle();
        Assert.Empty(open.Paper.Dressed);
        open.Paper.Commit("你");
        Assert.IsType<Sight.Diagram>(open.Paper.Look(3).Figure!.Sight);
    });

    [Fact]
    public void 导出和打印带着公式和图表_没翻到过的图也在() => Writing("用 $a<b$ 说\n\n$$\nx^2 \\tag{1}\n$$\n\n" + Chart + "\n\n![景](a.png)", async open =>
    {
        open.Desk.Folder.Put(EditorTests.Png(120, 80), "a.png");
        // 只看着源码，图没有在屏幕上排过。
        open.Editor.Detach();
        open.Model.Diagrams = new Diagrams(new Artist());
        var page = await WebPage.Of(open.Editor, open.Editor.Page.Skin, names => names[0]);
        Assert.Contains("<math><semantics>", page);
        Assert.Contains("<math display=\"block\">", page);
        Assert.Contains("a&lt;b", page);
        Assert.Contains("<figure class=\"drawn\"", page);
        Assert.Contains("<title>graph TD\nA--&gt;B</title>", page);
        Assert.Contains("data:image/png;base64,", page);
        Assert.Contains("Markio Math", page);
        Assert.DoesNotContain("$$", page);
        Assert.DoesNotContain("```", page);
        // 没有公式的不带那份字体。
        Assert.DoesNotContain("Markio Math", WebPage.Of("题", "平常的一段", open.Editor.Page.Skin, names => names[0], _ => null));
    });
}
