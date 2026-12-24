using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class KeyTests
{
    /// <summary><c>|</c> 是光标，<c>‹ ›</c> 是选区。表里的竖线会和光标混，那里用 <c>^</c>。</summary>
    private static string On(string marked, TextKey key, char caret = '|')
    {
        var signs = caret == '|' ? "|‹›" : caret.ToString();
        var text = string.Concat(marked.Where(it => !signs.Contains(it)));
        var select = marked.Contains(caret) ? Span.At(marked.IndexOf(caret)) : new Span(marked.IndexOf('‹'), marked.IndexOf('›') - 1);
        var draft = new Draft(text);
        if (draft.Press(key, select) is not { } change) return "照平常";
        // 给出去的改动和自己改的一样。
        Assert.Equal(text.With(change.Edits), draft.Text);
        var (start, end) = change.Select ?? default;
        return start == end ? draft.Text.Insert(start, caret.ToString()) : draft.Text.Insert(end, "›").Insert(start, "‹");
    }

    private static string Table(string marked, TextKey key) => On(marked, key, '^');

    [Theory]
    [InlineData("茶|水", "茶\n\n|水"), InlineData("茶|\n\n水", "茶\n\n|\n\n水"), InlineData("# 题|", "# 题\n\n|"), InlineData("- 绿茶|", "- 绿茶\n- |")]
    [InlineData("  * 绿|茶", "  * 绿\n  * |茶"), InlineData("- [x] 买茶|", "- [x] 买茶\n- [ ] |")]
    [InlineData("1. [x] 买茶|\n2. [ ] 烧水\n3. 坐下", "1. [x] 买茶\n2. [ ] |\n3. [ ] 烧水\n4. 坐下")]
    [InlineData("1. 温杯|\n2. 投茶\n3. 冲水\n", "1. 温杯\n2. |\n3. 投茶\n4. 冲水\n")]
    [InlineData("1. 温杯|\n   - 用沸水\n2. 投茶", "1. 温杯\n2. |\n   - 用沸水\n3. 投茶")]
    [InlineData("> 山水上|", "> 山水上\n>\n> |"), InlineData("> - 山水|", "> - 山水\n> - |"), InlineData("- 茶\n  后半|句", "- 茶\n  后半\n\n  |句")]
    [InlineData("```\n  a|\n```", "```\n  a\n  |\n```"), InlineData("|- 茶", "照平常"), InlineData("上|\r\n下\r\n", "上\r\n\r\n|\r\n下\r\n")]
    public void 回车另起一段_列表接着往下写(string from, string to) => Assert.Equal(to, On(from, TextKey.Enter));

    [Theory]
    [InlineData("- 茶\n- |", "- 茶\n\n|"), InlineData("- 茶\n  - 绿\n  - |", "- 茶\n  - 绿\n- |"), InlineData("> 山\n> |", "> 山\n\n|"), InlineData("> 山\n>\n> |", "> 山\n>\n|")]
    [InlineData("> - 山\n> - |", "> - 山\n>\n> |"), InlineData("茶\n|", "照平常")]
    public void 空着的一项再按回车就退出来(string from, string to) => Assert.Equal(to, On(from, TextKey.Enter));

    [Theory]
    [InlineData("- |茶", "|茶"), InlineData("- 水\n- |茶", "- 水\n\n|茶"), InlineData("- 水\n  - |茶", "- 水\n- |茶"), InlineData("- [ ] |茶", "|茶"), InlineData("## |茶", "|茶")]
    [InlineData("> |茶", "|茶"), InlineData("> 水\n> |茶", "> 水\n\n|茶"), InlineData("水\n\n|茶", "水|茶"), InlineData("水\n\n|", "水|"), InlineData("水|茶", "照平常")]
    [InlineData("```\na\n```\n\n|茶", "照平常")]
    public void 退格先去掉记号再并到上一段(string from, string to) => Assert.Equal(to, On(from, TextKey.Backspace));

    [Fact]
    public void 列表里按制表键换一层()
    {
        Assert.Equal("- 水\n  - 茶|\n    - 绿\n- 杯", On("- 水\n- 茶|\n  - 绿\n- 杯", TextKey.Tab));
        Assert.Equal("- 水\n- 茶|\n  - 绿\n- 杯", On("- 水\n  - 茶|\n    - 绿\n- 杯", TextKey.BackTab));
        Assert.Equal("1. 水\n   2. 茶|", On("1. 水\n2. 茶|", TextKey.Tab));
        Assert.Equal("- [ ] 水\n  - [ ] 茶|", On("- [ ] 水\n- [ ] 茶|", TextKey.Tab));
        Assert.Equal("> - 水\n>   - 茶|", On("> - 水\n> - 茶|", TextKey.Tab));
        // 第一项没有上一项可跟。
        Assert.Equal("- 茶|", On("- 茶|", TextKey.Tab));
        Assert.Equal("- 茶|", On("- 茶|", TextKey.BackTab));
        // 正文行首加空格会变成代码。
        Assert.Equal("茶|", On("茶|", TextKey.Tab));
        Assert.Equal("```\n    |a\n```", On("```\n|a\n```", TextKey.Tab));
        Assert.Equal("```\n    ‹a\n      b›\n```", On("```\n‹a\n  b›\n```", TextKey.Tab));
        Assert.Equal("```\n‹a\nb›\n```", On("```\n    ‹a\n  b›\n```", TextKey.BackTab));
    }

    [Fact]
    public void 表格里回车加一行_制表键换格()
    {
        const string sheet = "| a | b |\n|---|---|\n";
        Assert.Equal("| a | b |\n|---|---|\n| ^ |  |\n| 1 | 2 |", Table("| a^ | b |\n|---|---|\n| 1 | 2 |", TextKey.Enter));
        Assert.Equal(sheet + "| 1 | 2 |\n| ^ |  |", Table(sheet + "| 1^ | 2 |", TextKey.Enter));
        Assert.Equal(sheet + "| 1 | 2 |\n\n^", Table(sheet + "| 1 | 2 |\n|  |^  |", TextKey.Enter));
        Assert.Equal(sheet + "| 1 | ‹2› |", Table(sheet + "| 1^ | 2 |", TextKey.Tab));
        Assert.Equal(sheet + "| ‹1› | 2 |", Table("| a | b^ |\n|---|---|\n| 1 | 2 |", TextKey.Tab));
        Assert.Equal(sheet + "| 1 | 2 |\n| ^ |  |", Table(sheet + "| 1 | 2^ |", TextKey.Tab));
        Assert.Equal("| a | ‹b› |\n|---|---|\n| 1 | 2 |", Table(sheet + "| 1^ | 2 |", TextKey.BackTab));
        Assert.Equal(sheet + "| 1^ | 2 |", Table(sheet + "| 1 | ^2 |", TextKey.Backspace));
    }

    [Theory]
    [InlineData("用‹山水›上", "用**‹山水›**上"), InlineData("用**‹山水›**上", "用‹山水›上"), InlineData("用‹**山水**›上", "用‹山水›上"), InlineData("用|上", "用**|**上")]
    [InlineData("用**|**上", "用|上"), InlineData("用**山|水**上", "用山|水上"), InlineData("‹用**山水**上›", "**‹用山水上›**")]
    [InlineData("‹甲\n\n- 乙›", "**‹甲**\n\n- **乙›**"), InlineData("```\n‹a›\n```", "照平常")]
    public void 加粗再按一次去掉(string from, string to) => Assert.Equal(to, On(from, TextKey.Strong));

    [Fact]
    public void 别的样式和加粗一样()
    {
        Assert.Equal("用‹ ==山水== ›上", On("用‹ 山水 ›上", TextKey.Highlight));
        Assert.Equal("*‹用**山›水***上", On("‹用**山›水**上", TextKey.Emphasis));
    }

    [Theory]
    [InlineData("见‹水经注›。", "见[水经注](|)。"), InlineData("见|。", "见[|]()。"), InlineData("|", "[|]()"), InlineData("```\n‹a›\n```", "照平常")]
    public void 链接(string from, string to) => Assert.Equal(to, On(from, TextKey.Link));

    [Fact]
    public void 换成标题列表引用()
    {
        Assert.Equal("## 茶|", On("茶|", TextKey.Heading(2)));
        Assert.Equal("茶|", On("## 茶|", TextKey.Heading(2)));
        Assert.Equal("# 茶|", On("- 茶|", TextKey.Heading(1)));
        Assert.Equal("1. ‹甲\n2. 乙\n3. 丙›", On("‹甲\n乙\n丙›", TextKey.Numbers));
        Assert.Equal("- [ ] ‹甲\n- [ ] 乙›", On("- ‹甲\n- 乙›", TextKey.Tasks));
        Assert.Equal("> ‹甲\n>\n> 乙›", On("‹甲\n\n乙›", TextKey.Quote));
        Assert.Equal("‹甲\n\n乙›", On("> ‹甲\n>\n> 乙›", TextKey.Quote));
        Assert.Equal("甲|\n- 乙", On("- 甲|\n- 乙", TextKey.Body));
        Assert.Equal("- |", On("|", TextKey.Dots));
    }

    [Fact]
    public void 勾选()
    {
        foreach (var (text, want) in ((string, string)[])[("- [ ] 买茶", "- [x] 买茶"), ("- [x] 买茶", "- [ ] 买茶")])
        {
            var draft = new Draft(text);
            Assert.Single(draft.Press(TextKey.Check, Span.At(7))!.Edits);
            Assert.Equal(want, draft.Text);
        }
        Assert.Null(new Draft("茶").Press(TextKey.Check, Span.At(0)));
    }

    [Theory]
    [InlineData("茶|水\n还是这段\n\n下一段", "茶水\n还是这段\n\n![](a.svg)\n\n|\n\n下一段"), InlineData("茶\n\n|\n\n下", "茶\n\n![](a.svg)\n\n|\n\n下")]
    [InlineData("|", "![](a.svg)\n\n|"), InlineData("- 甲|\n- 乙\n\n下", "- 甲\n- 乙\n\n![](a.svg)\n\n|\n\n下"), InlineData("茶|", "茶\n\n![](a.svg)\n\n|")]
    [InlineData("|\n茶", "![](a.svg)\n\n|\n\n茶"), InlineData("# 题|\n茶", "# 题\n茶\n\n![](a.svg)\n\n|")]
    public void 另起一段放进去(string from, string to) => Assert.Equal(to, On(from, TextKey.Insert("![](a.svg)")));

    [Theory]
    [InlineData("|", "$$\n|\n$$\n\n"), InlineData("茶|", "茶\n\n$$\n|\n$$\n\n"), InlineData("上\n|\n下", "上\n\n$$\n|\n$$\n\n\n\n下")]
    public void 放进去以后光标停在里面(string from, string to) => Assert.Equal(to, On(from, TextKey.Open("$$\n\n$$", 3)));

    /// <summary>不出界、不切开字、改动不重叠，光标还在文字里，内容里的字一个不少。</summary>
    [Fact]
    public void 随便按键都不会改坏()
    {
        TextKey[] keys =
        [
            TextKey.Enter, TextKey.Backspace, TextKey.Tab, TextKey.BackTab, TextKey.Strong, TextKey.Code, TextKey.Link, TextKey.Heading(2), TextKey.Numbers,
            TextKey.Tasks, TextKey.Quote, TextKey.Body, TextKey.Insert("![](a.svg)"),
        ];
        var dice = new Dice(9);
        for (var round = 0; round < 1500; round++)
        {
            var text = dice.Scramble(18);
            var select = dice.Select(text, 0.5);
            foreach (var key in keys)
            {
                var draft = new Draft(text);
                if (draft.Press(key, select) is not { } change) continue;
                var (now, to, where) = (text.With(change.Edits), text.Length, $"{key} {text.Show()} {select}");
                foreach (var (range, _) in change.Edits)
                {
                    Assert.True(range.End <= to, $"从后往前，互不重叠：{where}");
                    to = range.Start;
                }
                var at = change.Select ?? default;
                Assert.True(IsEdge(at.Start) && IsEdge(at.End) && draft.Text == now, where);
                // 选了字再按回车，选中的那几个本来就要换掉。
                if (key != TextKey.Enter || select.IsEmpty) Assert.True(Words(now) == Words(text), where);
                draft.Undo();
                Assert.Equal(text, draft.Text);

                bool IsEdge(int place) => place == now.Length || place < now.Length && !char.IsLowSurrogate(now[place]);
            }
        }

        // 只有全角空格的一行算空行，可以整行让给新的一块。
        static string Words(string text) => string.Concat(text.Where(unit => unit > 0xFF && unit != '\u3000'));
    }

    [Fact]
    public void 给出去的那一份没有账号()
    {
        var (text, count) = AccountBlocks.Strip("甲\n\n```server\npassword: NOPE1\n```\n\n乙\n\n> ```server\n> password: NOPE2\n> ```\n\n丙\n");
        Assert.Equal(2, count);
        Assert.DoesNotContain("NOPE", text);
        Assert.All((string[])["甲", "乙", "丙"], it => Assert.Contains(it, text));
        Assert.Equal(("甲\r\n", 0), AccountBlocks.Strip("甲\r\n"));
        Assert.DoesNotContain("NOPE", AccountBlocks.Strip("甲\n\n```server\npassword: NOPE3\n").Text);
    }
}
