using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class AnalyzeTests
{
    private static List<string> Tags(string text) =>
    [
        .. Analysis.Analyze(text).Tags.Select(tag =>
        {
            // 位置切出来正好是井号加名字。
            Assert.Equal("#" + tag.Name, text.Cut(tag.Range));
            return tag.Name;
        }),
    ];

    /// <summary>每个链接写成一行，位置切出来的原文也一起比。</summary>
    [Fact]
    public void 链接的种类和位置()
    {
        const string text = "[文字](茶.md#泡法 \"题\") ![图](<a b.png>) [引用][ref] <https://a.com/x#y> a@b.com\n\n[ref]: ./%E4%B9%99.md '名'\n";
        var lines = Analysis.Analyze(text).Links.Select(it =>
            $"{Case.NameOf(it.Kind)} {it.Target}{(it.Anchor is null ? "" : "#" + it.Anchor)}{(it.Label is null ? "" : "|" + it.Label)} 〔{text.Cut(it.Range)}〕〔{text.Cut(it.TargetRange)}〕");
        Assert.Equal(
            [
                "markdown 茶.md#泡法|文字 〔[文字](茶.md#泡法 \"题\")〕〔茶.md〕", "image a b.png|图 〔![图](<a b.png>)〕〔a b.png〕",
                "markdown ./乙.md|引用 〔[引用][ref]〕〔./%E4%B9%99.md〕", "auto https://a.com/x#y 〔<https://a.com/x#y>〕〔https://a.com/x〕",
                "auto mailto:a@b.com 〔a@b.com〕〔a@b.com〕",
            ], lines);
    }

    [Fact]
    public void 小节按标题划分_引用里的标题不影响外面()
    {
        var found = Analysis.Analyze("开头\n\n# 一\n\n甲\n\n> ## 引用里\n> 乙\n\n丙\n\n## 二\n\n丁\n");
        Assert.Equal(["开头 -", "一 0", "甲 0", "引用里 1", "乙 1", "丙 0", "二 2", "丁 2"], found.Blocks.Select(it => $"{it.Text} {it.Section?.ToString() ?? "-"}"));
        Assert.Equal("一", found.Title);
    }

    [Fact]
    public void 折行的中文接回去没有空格()
    {
        Assert.Equal(["第一行，第二行 abc def"], Analysis.Analyze("第一行，\n第二行\nabc\ndef").Blocks.Select(it => it.Text));
        Assert.Equal(["一 二 三"], Analysis.Analyze("一  \n二<br>三").Blocks.Select(it => it.Text));
    }

    [Fact]
    public void 图片说明里再套图片()
    {
        var links = Analysis.Analyze("![甲 ![乙](b.png)](a.png) ![丙](c.png)").Links;
        Assert.Equal(["a.png", "b.png", "c.png"], links.Select(it => it.Target));
        Assert.Equal(["甲 乙", null, "丙"], links.Select(it => it.Label));
    }

    [Fact]
    public void 标签认得出的写法()
    {
        Assert.Equal(["茶", "读书/唐代", "todo-list", "a_b"], Tags("#茶 和 #读书/唐代 以及 #todo-list、#a_b"));
        Assert.Equal(["括号里", "引号里", "逗号后", "句号后"], Tags("（#括号里）“#引号里”，#逗号后。#句号后"));
        Assert.Equal(["话题"], Tags("#话题# 后面"));
        Assert.Equal(["粗", "亮"], Tags("**#粗** ==#亮=="));
        // 点不能写进标签。
        Assert.Equal(["v1"], Tags("#v1.0"));
        Assert.Equal(["tháng_12", "ไทย"], Tags("#tháng_12 #ไทย"));
        Assert.Equal(["读书", "读书", "读书", "a"], Tags("#读书/ #读书//唐代 #/x #读书- #a/-"));
        // 5 位不是颜色。
        Assert.Equal(["fffff", "abcde"], Tags("#fffff #abcde"));
    }

    [Theory]
    [InlineData("#123"), InlineData("#3号楼"), InlineData("#fff"), InlineData("#FF8800"), InlineData("#ff8800cc"), InlineData("#abcd"), InlineData("C#")]
    [InlineData("茶#水"), InlineData("a#b"), InlineData("/#x"), InlineData("?a=#x"), InlineData("&#x41;"), InlineData("##标题"), InlineData("# 标题"), InlineData("#")]
    [InlineData("#！"), InlineData("#-"), InlineData("a.#b"), InlineData("\\#x"), InlineData("标题 {#id}"), InlineData("#___"), InlineData("#_1")]
    public void 不算标签的(string text) => Assert.Empty(Tags(text));

    [Fact]
    public void 锚点避开重复的()
    {
        Assert.Equal(["用法", "用法-1", "用法-1-1", "用法-2"], Assigned("用法", "用法", "用法-1", "用法"));
        Assert.Equal(["a-1", "a", "a-2"], Assigned("a-1", "a", "a"));
        Assert.Equal(["-1", "-2"], Assigned("🍵", "！！"));

        static IEnumerable<string> Assigned(params string[] names)
        {
            var used = new Anchors();
            return [.. names.Select(used.Assign)];
        }
    }
}
