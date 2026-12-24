using System.Text;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class LookTests
{
    private static Values<PaintLine> Painted(string text, Span? caret = null) => new Draft(text).Paint(0, caret).Lines;

    private static string NameOf(object kind) => kind is PaintKind.Heading heading ? $"Heading{heading.Level}" : kind.GetType().Name;

    private static string Kinds(string text) => string.Join(' ', Painted(text).Select(it => NameOf(it.Kind)));

    /// <summary>收起标记以后看到的字。</summary>
    private static string Shown(string text, Span? caret = null)
    {
        var (output, hidden) = (new StringBuilder(), Painted(text, caret).SelectMany(it => it.Hidden).ToList());
        for (var at = 0; at < text.Length; at++)
        {
            if (!hidden.Exists(it => it.Contains(at))) output.Append(text[at]);
        }
        return output.ToString();
    }

    private static IEnumerable<string> Runs(string text) => Painted(text).SelectMany(it => it.Runs).Select(it => $"{text.Cut(it.Range)} {NameOf(it.Kind)}");

    /// <summary>光标在 <paramref name="words"/> 前面。</summary>
    private static Span Before(string words, string text) => Span.At(text.IndexOf(words, StringComparison.Ordinal));

    [Fact]
    public void 行内的样子和收起来的标记()
    {
        const string text = "这是**重点**、*斜*、~~删~~、==亮==、`码`、$x^2$ 和 #茶/绿茶 😀**粗**";
        Assert.Equal("这是重点、斜、删、亮、码、 和 #茶/绿茶 😀粗", Shown(text));
        Assert.Equal(
            ["**重点** Strong", "*斜* Emphasis", "~~删~~ Strike", "==亮== Highlight", "`码` Code", "$x^2$ Formula", "#茶/绿茶 Tag", "**粗** Strong"], Runs(text));
        Assert.Equal("都要 和 里面有码 *不是斜体*", Shown("***都要*** 和 **里面有`码`** \\*不是斜体\\*"));
        // 跨行的强调两行各记一段。
        Assert.Equal(["**上 Strong", "下** Strong"], Runs("**上\n下**").Select(it => it.Replace("\n", "", StringComparison.Ordinal)));
    }

    [Fact]
    public void 中文标点旁边的加粗也认() => Assert.Equal("他说：“茶”好。（一）源", Shown("他说：**“茶”**好。**（一）**源"));

    [Fact]
    public void 光标碰到哪里只露出那里的标记()
    {
        const string text = "# 茶经\n\n用**山水**上，*江水*中\n\n```rust\na\n```\n";
        Assert.Equal("茶经\n\n用山水上，江水中\n\n\na\n\n", Shown(text));
        Assert.Equal("# 茶经\n\n用山水上，江水中\n\n\na\n\n", At("经"));
        Assert.Equal("茶经\n\n用**山水**上，江水中\n\n\na\n\n", At("**山水"));
        // 紧挨着也算碰到。
        Assert.Equal("茶经\n\n用**山水**上，江水中\n\n\na\n\n", At("上，"));
        Assert.Equal("茶经\n\n用山水上，江水中\n\n\na\n\n", At("，"));
        Assert.Equal("茶经\n\n用山水上，江水中\n\n```rust\na\n```\n", At("a\n"));
        // 全选只看两头，中间的不冒出来。
        Assert.Equal("# 茶经\n\n用山水上，江水中\n\n\na\n\n", Shown(text, new Span(0, text.Length)));

        static string At(string words) => Shown(text, Before(words, text));
    }

    [Fact]
    public void 露出来的标记单独报_账号块平时整行收着()
    {
        const string text = "用**山水**上\n\n```credential\n密码 1\n```\n尾";
        Assert.Empty(Signs(0));
        Assert.Equal(["**", "**"], Signs(2));
        Assert.Equal("用山水上\n\n\n\n\n尾", Shown(text));
        Assert.Equal("用山水上\n\n```credential\n密码 1\n```\n尾", Shown(text, Before("密码", text)));

        static IEnumerable<string> Signs(int at) => Painted(text, Span.At(at)).SelectMany(it => it.Shown).Select(it => text.Cut(it));
    }

    [Fact]
    public void 链接收起地址_图片单独成段才占一整块()
    {
        const string text = "见 [水经注](读书/水经注.md#河水)、[[茶|喝茶]]、[[茶]]、<https://a.cn/x>、https://b.cn";
        Assert.Equal("见 水经注、喝茶、茶、https://a.cn/x、https://b.cn", Shown(text));
        Assert.Equal(
            [
                new RunKind.Link("读书/水经注.md", "河水", false), new RunKind.Link("茶", null, false), new RunKind.Link("茶", null, false),
                new RunKind.Link("https://a.cn/x", null, true), new RunKind.Link("https://b.cn", null, true),
            ], Painted(text).SelectMany(it => it.Runs).Select(it => it.Kind));
        Assert.Equal(
            [
                new PaintKind.Picture("手写/一张.svg", "先温杯"), PaintKind.Gap.It, new PaintKind.Picture("图/壶.png", ""), PaintKind.Gap.It, PaintKind.Body.It,
            ], Painted("![先温杯](手写/一张.svg)\n\n![[图/壶.png]]\n\n字里的 ![小图](a.png)").Select(it => it.Kind));
    }

    [Fact]
    public void 每一行是什么()
    {
        const string text = """
            ---
            title: 茶
            ---
            # 茶经 #

            正文
            第二行

            ```rust
            let a = 1;
            ```

            | a | b |
            |---|---|
            | 1 | 2 |

            ---

            $$
            x
            $$

            $$E=mc^2$$

            <div>
            </div>

            [^1]: 注

            小标题
            ---

            """;
        Assert.Equal("Front Front Front Heading1 Gap Body Body Gap Fence Code Fence Gap TableHead TableRule Table Gap Rule Gap Drawing Drawing Drawing Gap Drawing Gap "
            + "Html Html Gap Footnote Gap Heading2 Heading2 Blank", Kinds(text));
        var seen = Shown(text);
        Assert.Contains("\n茶经\n", seen, StringComparison.Ordinal);
        Assert.Contains("\nlet a = 1;\n", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("rust", seen, StringComparison.Ordinal);
        Assert.Contains("\n小标题\n\n", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("mc", seen, StringComparison.Ordinal);
        Assert.Contains(new PaintKind.Drawing(false, "E=mc^2", true, true, false), Painted(text).Select(it => it.Kind));
    }

    [Fact]
    public void 公式和图表整块收放()
    {
        const string text = "上\n\n$$\na\n\n+ b\n$$\n\n```mermaid\ngraph TD\n```\n\n$\\无 x$ 和 $a$";
        string[] shut = ["公式 收 1 0", "公式 收 1 0", "公式 收 0 0", "公式 收 1 0", "公式 收 1 0"], wide = ["图表 收 1 0", "图表 收 1 0", "图表 收 1 0"];
        Assert.Equal([.. shut, .. wide], Open(null));
        Assert.Equal([.. shut, .. wide], Open(0));
        // 光标在里面空着的一行，整块都露出来。
        Assert.Equal(["公式 开 0 1", "公式 开 0 1", "公式 开 0 0", "公式 开 0 1", "公式 开 0 1", .. wide], Open(8));
        // 排不出来的照原文放着，不认得的图表照代码放着。
        Assert.EndsWith("\\无 x 和 ", Shown(text), StringComparison.Ordinal);
        Assert.Equal("Fence Code Fence", Kinds("```dot\ndigraph {}\n```"));
        Assert.Equal("Fence Math Fence", Kinds("$$\n\\没有这个命令\n$$"));

        static IEnumerable<string> Open(int? caret) => from line in Painted(text, caret is { } at ? Span.At(at) : null)
            where line.Kind is PaintKind.Drawing
            let own = (PaintKind.Drawing)line.Kind
            select $"{(own.IsDiagram ? "图表" : "公式")} {(own.IsOpen ? "开" : "收")} {line.Hidden.Count} {line.Shown.Count}";
    }

    [Fact]
    public void 代码照语言分色()
    {
        Assert.Equal(["let Keyword", "\"茶\" String", "// 注 Comment", "foo Name", "1 Number", "Tea Name"], Inks("```swift\nlet a = \"茶\" // 注\nfoo(1, Tea.x)\n```"));
        Assert.Equal(["/* 一 Comment", "二 */ Comment"], Inks("```js\n/* 一\n二 */ a\n```"));
        Assert.Equal(["'''一 String", "二''' String"], Inks("> - ```py\n>   x = '''一\n>   二'''\n>   ```"));
        Assert.Equal(["a Keyword", "href Name", "\"#\" String", "a Keyword"], Inks("```html\n<a href=\"#\">if</a>\n```"));
        Assert.Equal(["\"a\" Name", "\"b\" String", "\"c\" Name", "1.5 Number"], Inks("```json\n{\"a\": \"b\", \"c\": 1.5}\n```"));
        Assert.Equal(["+ 加 String", "- 减 Keyword"], Inks("```diff\n+ 加\n- 减\n 照旧\n```"));
        Assert.Equal(["SELECT Keyword", "-- 注 Comment"], Inks("```sql\nSELECT a -- 注\n```"));
        Assert.Empty(Inks("```没听说过\nlet a = 1\n```"));
        Assert.Empty(Inks("```\nlet a = 1\n```"));
        // 引号没收尾，只到这一行。
        Assert.Equal(["char Keyword", "\"b String", "int Keyword"], Inks("```c\nchar *a = \"b\nint c;\n```"));

        static IEnumerable<string> Inks(string text) => Painted(text).SelectMany(it => it.Runs).Where(it => it.Kind is RunKind.Ink).Select(it => $"{text.Cut(it.Range)} {((RunKind.Ink)it.Kind).Of}");
    }

    [Fact]
    public void 代码里改一个字只重涂颜色变了的行()
    {
        var text = "```js\n" + string.Concat(Enumerable.Repeat("let a = 1;\n", 200)) + "```\n";
        var draft = new Draft(text);
        var first = draft.Paint(0, Span.At(20));
        draft.Edit(Span.At(20), "b");
        var second = draft.Paint(first.Ticket, Span.At(21));
        Assert.Single(second.Lines);
        // 开了一段注释没收，后面全变色。
        draft.Edit(Span.At(6), "/*");
        Assert.True(draft.Paint(second.Ticket, Span.At(8)).Lines.Count > 195);
    }

    [Theory]
    [InlineData("上\n\n下\n\n\n\n尾\n\n", "Body Gap Body Gap Blank Gap Body Gap Blank"), InlineData("", "Blank"), InlineData("\n上", "Blank Body")]
    [InlineData("\n\n\n", "Blank Blank Blank Blank")]
    public void 空行是段距还是真的空着(string text, string want) => Assert.Equal(want, Kinds(text));

    [Fact]
    public void 列表引用提示块套在一起()
    {
        const string text = "> [!tip]- 水温\n> 九十度\n>\n> - 绿茶\n>   八十度\n>   1. 头泡\n>   2. [x] 二泡\n\n- [ ] 买茶\n  - 白茶\n    ```\n      缩进两格\n    ```\n";
        var look = Painted(text);
        Assert.Equal(
            [
                "1 0 ", "1 0 ", "1 0 ", "1 1 - ", "1 1 ", "1 2 1. ", "1 2 2. [x] ", "0 0 ", "0 1 - [ ] ", "0 2 - ", "0 2 ", "0 2 ", "0 2 ", "0 0 ",
            ], look.Select(it => $"{it.Quote} {it.Level} {(it.Bullet is null ? "" : text.Cut(it.Bullet.Range))}"));
        Assert.Equal(new PaintKind.Callout("tip"), look[0].Kind);
        Assert.Equal(PaintKind.Gap.It, look[2].Kind);
        var task = Assert.IsType<BulletKind.Task>(look[6].Bullet!.Kind);
        Assert.True(task.IsDone && text[task.Mark] == 'x');
        // 该收的缩进都收起来，代码自己的留着。
        Assert.Equal("水温\n九十度\n\n- 绿茶\n八十度\n1. 头泡\n2. [x] 二泡\n\n- [ ] 买茶\n- 白茶\n\n  缩进两格\n\n", Shown(text));
    }

    [Fact]
    public void 表格给出每一格在哪里()
    {
        const string text = "| 茶类 | 水温 |  |\n|:--|--:|:-:|\n| 绿茶 | **80** \\| 85 |  |\n白茶|90\n";
        var look = Painted(text);
        Assert.Equal(["茶类 Start", "水温 End", " Center"], Cells(0));
        Assert.Equal("**80** \\| 85 End", Cells(2)[1]);
        Assert.Equal(["白茶 Start", "90 End"], Cells(3).Take(2));
        Assert.Equal("茶类水温\n\n绿茶80 | 85\n白茶90\n", Shown(text));

        List<string> Cells(int line) => [.. look[line].Cells.Select(it => $"{text.Cut(it.Range)} {it.Align}")];
    }

    [Fact]
    public void 账号块只说有一块()
    {
        const string text = "```server\nhost: a\npassword: 暗号\n```\n";
        Assert.All(Painted(text).Take(4), it => Assert.True(it.Kind is PaintKind.Credential && it.Runs.Count == 0));
        Assert.Equal("\n\n\n\n", Shown(text));
    }

    [Fact]
    public void 改一处只重涂那一行_光标离开的那行也跟着收起()
    {
        var text = "# 第一章\n\n同一包茶，换一壶水就是**另一杯**。\n\n- 绿茶\n- 白茶\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n".Repeat(50);
        var draft = new Draft(text);
        var first = draft.Paint(0, Span.At(5));
        var at = Before("同一", text).Start;
        draft.Edit(Span.At(at), "字");
        var second = draft.Paint(first.Ticket, Span.At(at + 1));
        // 只涂这一行，和光标离开的标题。
        Assert.Equal(2, second.Lines.Count);
        Assert.Empty(draft.Paint(second.Ticket, Span.At(at + 1)).Lines);
        // 认不得的票据就给整篇。
        Assert.True(draft.Paint(12345, Span.At(0)).Lines.Count > 500);
    }

    [Fact]
    public void 没在写时标记全收着_来回切换只重涂碰到的行()
    {
        const string text = "# 题\n\n用**山水**上\n\n*江水*中\n\n```credential\n密码 1\n```\n";
        var draft = new Draft(text);
        var first = draft.Paint(0, null);
        Assert.All(first.Lines, it => Assert.Empty(it.Shown));
        Assert.Equal([new Span(0, 2)], first.Lines[0].Hidden);
        var caret = Before("山水", text);
        var writing = draft.Paint(first.Ticket, caret);
        Assert.Equal(new Span(5, 14), Assert.Single(writing.Lines).Range);
        Assert.Equal(2, writing.Lines[0].Shown.Count);
        var still = draft.Paint(writing.Ticket, caret);
        Assert.Empty(still.Lines);
        var away = draft.Paint(still.Ticket, null);
        Assert.Equal([first.Lines[2]], away.Lines);
        Assert.Empty(draft.Paint(away.Ticket, null).Lines);
        // 光标在开头时标题的井号要露出来。
        Assert.Equal(new Span(0, 4), Assert.Single(draft.Paint(away.Ticket, Span.At(0)).Lines).Range);
    }

    [Fact]
    public void 结尾有空行时也只重涂那一行()
    {
        var draft = new Draft("甲\n\n乙\n\n丙\n");
        var first = draft.Paint(0, Span.At(0));
        draft.Edit(Span.At(1), "一");
        Assert.Single(draft.Paint(first.Ticket, Span.At(2)).Lines);
    }
}
