using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class RenameTests
{
    /// <summary>返回改名以后 <paramref name="at"/> 这篇的内容。</summary>
    private static string Renamed(string files, string at, string text, string old, string now) =>
        Links.Retarget(text, at, old, now, new Catalog(files.Split(' '))) ?? text;

    [Theory]
    [InlineData("[[茶]] [[茶#源|x]] [[茶.md]]", "读书/绿茶.md", "[[绿茶]] [[绿茶#源|x]] [[绿茶.md]]")]
    [InlineData("[[读书/茶]] [[/读书/茶]]", "读书/绿茶.md", "[[读书/绿茶]] [[/读书/绿茶]]")]
    [InlineData("[[./读书/茶]] [[读书\\茶.md]]", "喝/茶.md", "[[./喝/茶]] [[喝/茶.md]]")]
    // 只写名字的，搬了家也还找得到。
    [InlineData("[[茶]] [[没有]]", "喝/茶.md", "[[茶]] [[没有]]")]
    // 不再是文档，扩展名就不能省。
    [InlineData("[[茶]]", "读书/水/茶.txt", "[[茶.txt]]")]
    public void 双链跟着改名(string text, string now, string want) => Assert.Equal(want, Renamed("读书/茶.md 读书/水.md 笔记.md 图/a.png", "笔记.md", text, "读书/茶.md", now));

    [Fact]
    public void 双链改名以后重名就加长()
    {
        const string files = "读书/茶.md 喝/绿茶.md 笔记.md";
        Assert.Equal("[[读书/绿茶]]", Renamed(files, "笔记.md", "[[茶]]", "读书/茶.md", "读书/绿茶.md"));
        // 没改名的也要写清楚，不能被新来的顶掉。
        Assert.Equal("[[喝/绿茶]]", Renamed(files, "笔记.md", "[[绿茶]]", "读书/茶.md", "读书/绿茶.md"));
        Assert.Equal("[[喝/绿茶]]", Renamed(files, "笔记.md", "[[绿茶]]", "读书/茶.md", "绿茶.md"));
        Assert.Equal("[[茶]]", Renamed("a/x/茶.md a/笔记.md x/绿茶.md", "a/笔记.md", "[[茶]]", "a/x/茶.md", "x/茶.md"));
    }

    [Fact]
    public void 普通链接照相对路径改()
    {
        const string files = "读书/茶.md 读书/笔记.md 图/a.png 笔记.md";
        const string text = "[x](茶.md#源) ![](../图/a.png \"题\") [y](./茶.md) [z](/读书/茶.md) [w](茶)";
        Assert.Equal(
            "[x](../喝/绿%20茶.md#源) ![](../图/a.png \"题\") [y](../喝/绿%20茶.md) [z](/喝/绿%20茶.md) [w](../喝/绿%20茶)",
            Renamed(files, "读书/笔记.md", text, "读书/茶.md", "喝/绿 茶.md"));
        // 整个文件夹搬走。
        Assert.Equal(text.Replace("../图", "图", StringComparison.Ordinal), Renamed(files, "读书/笔记.md", text, "图", "读书/图"));
    }

    [Fact]
    public void 文档自己搬家_相对路径也要改()
    {
        const string files = "读书/茶.md 读书/笔记.md 图/a.png 读书/图/b.png";
        const string text = "[x](茶.md) ![](../图/a.png) <img src=\"图/b.png\"> [[茶]] [[图/b.png]] [y](/图/a.png) [站外](https://a.com/茶.md)";
        Assert.Equal(
            "[x](../../读书/茶.md) ![](../../图/a.png) <img src=\"../../读书/图/b.png\"> [[茶]] [[图/b.png]] [y](/图/a.png) [站外](https://a.com/茶.md)",
            Renamed(files, "读书/笔记.md", text, "读书/笔记.md", "草稿/2026/笔记.md"));
        Assert.Equal(text.Replace("](../图", "](../../图", StringComparison.Ordinal), Renamed(files, "读书/笔记.md", text, "读书", "旧/读书"));
    }

    [Theory]
    [InlineData("[x](%E8%AF%BB%E4%B9%A6/%E8%8C%B6.md)", "[x](%E8%AF%BB%E4%B9%A6/%E6%B0%B4%20%281.md)")]
    [InlineData("[x](<读书/茶.md>)", "[x](<读书/水 %281.md>)")]
    [InlineData("[a][r] [b][r]\n\n[r]: 读书/茶.md 't'\n", "[a][r] [b][r]\n\n[r]: 读书/水%20%281.md 't'\n")]
    public void 编码和括号照原样(string text, string want) => Assert.Equal(want, Renamed("读书/茶.md 笔记.md", "笔记.md", text, "读书/茶.md", "读书/水 (1.md"));

    [Fact]
    public void 名字里有特殊字符也指得回去()
    {
        var files = new Catalog(["a/茶.md", "b/笔记.md"]);
        files.AddAlias("别名", "a/茶.md");
        foreach (var name in (string[])["C# 入门.md", "a|b.md", "100%25.md", "[x].md", "说明:1.md", "a&lt;b.md", "什么?.md", "a`$.md", " x .md"])
        {
            foreach (var to in (string[])["a/" + name, "b/" + name, name])
            {
                foreach (var text in (string[])["[[茶]]", "[[a/茶.md]]", "[x](../a/茶.md)", "[x](a/茶)", "[x](<茶.md>)", "| [[a/茶\\|x]] |\n| - |\n"])
                {
                    var changed = Links.Retarget(text, "b/笔记.md", "a/茶.md", to, files) ?? text;
                    var found = Links.Resolve(Analysis.Analyze(changed).Links[0].Target, "b/笔记.md", new Catalog([to, "b/笔记.md"]));
                    Assert.True(found is [var only] && only == to, $"{text} 改成了 {changed}");
                }
            }
        }
        Assert.Null(Links.Retarget("[[别名]]", "b/笔记.md", "a/茶.md", "a/水.md", files));
        // 别名被真名顶掉了。
        Assert.Equal("[[茶]]", Links.Retarget("[[别名]]", "b/笔记.md", "b/笔记.md", "别名.md", files));
    }

    [Fact]
    public void 只改大小写也跟着写对() =>
        Assert.Equal("[[tea]] [x](tea.md) [[tea]]", Renamed("Tea.md 笔记.md", "笔记.md", "[[Tea]] [x](Tea.md) [[tea]]", "Tea.md", "tea.md"));

    [Theory]
    [InlineData("[[茶]]"), InlineData("[x](没有.md)"), InlineData("[[#标题]]"), InlineData("[x](#标题)"), InlineData("[x]()")]
    public void 有歧义和找不到的不动(string text) => Assert.Equal(text, Renamed("a/茶.md b/茶.md 笔记.md", "笔记.md", text, "a/茶.md", "a/水.md"));

    [Theory]
    [InlineData("a/b/c.md", "a", "x/y", "x/y/b/c.md"), InlineData("ab/c.md", "a", "x", "ab/c.md"), InlineData("a.md", "a.md", "b.md", "b.md")]
    public void 挪了以后在哪里(string path, string old, string now, string want) => Assert.Equal(want, Links.Moved(path, old, now));

    [Theory]
    [InlineData("[[x]] $", "[[US$ (1)]] $"), InlineData("cost $5, see [[x]]", "cost $5, see [[US%24%20%281%29]]")]
    public void 会和前文配成一对的才全部编码(string text, string want) => Assert.Equal(want, Renamed("x.md 笔记.md", "笔记.md", text, "x.md", "US$ (1).md"));
}
