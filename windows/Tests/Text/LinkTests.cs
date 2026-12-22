using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class LinkTests
{
    /// <summary><paramref name="files"/> 用空格隔开。唯一的写成路径，多个用 <c>|</c> 隔开，找不到是空的。</summary>
    private static string Go(string files, string from, string target) => string.Join('|', Links.Resolve(target, from, new Catalog(files.Split(' '))));

    [Fact]
    public void 先相对再从根再全库()
    {
        const string files = "茶.md a/茶.md a/b/茶.md a/笔记.md c/水.md";
        Assert.Equal("a/茶.md", Go(files, "a/笔记.md", "茶"));
        Assert.Equal("茶.md", Go(files, "c/水.md", "茶"));
        Assert.Equal("a/b/茶.md", Go(files, "a/笔记.md", "b/茶"));
        Assert.Equal("a/b/茶.md", Go(files, "c/水.md", "b/茶"));
        Assert.Equal("c/水.md", Go(files, "a/b/茶.md", "水"));
        // 空的就是本文。
        Assert.Equal("a/b/茶.md", Go(files, "a/b/茶.md", ""));
    }

    [Theory]
    [InlineData("a/笔记.md", "/茶.md", "茶.md"), InlineData("a/笔记.md", "../茶", "茶.md"), InlineData("a/笔记.md", "./茶", "a/茶.md"), InlineData("c/水.md", "./茶", "")]
    [InlineData("a/笔记.md", "/水", ""), InlineData("a/笔记.md", "../../茶.md", ""), InlineData("a/笔记.md", "../c/./水.md", "c/水.md")]
    [InlineData("a/笔记.md", "..\\c\\水.md", "c/水.md")]
    public void 写明从哪里算起的不到别处找(string from, string target, string want) => Assert.Equal(want, Go("茶.md a/茶.md a/笔记.md c/水.md", from, target));

    [Theory]
    [InlineData("v1.0", "v1.0.md"), InlineData("旧", "旧.markdown"), InlineData("茶", "茶.md"), InlineData("茶.markdown", "茶.markdown")]
    [InlineData("画.excalidraw", "画.excalidraw.md"), InlineData("图", ""), InlineData("无扩展名", "无扩展名")]
    public void 扩展名可以省略_附件要写全(string target, string want) =>
        Assert.Equal(want, Go("v1.0.md 图.png 旧.markdown 茶.md 茶.markdown 画.excalidraw.md 无扩展名", "x.md", target));

    [Theory]
    [InlineData("tea", "tea.md"), InlineData("Tea", "Tea.md"), InlineData("TEA", "Tea.md|tea.md"), InlineData("Cafe\u0301", "Caf\u00E9.md")]
    [InlineData("CAFE\u0301.MD", "Caf\u00E9.md"), InlineData("αβγ", "读书/ΑΒΓ.MD")]
    public void 写法不同也认得出_但一字不差的优先(string target, string want) => Assert.Equal(want, Go("Tea.md tea.md Caf\u00E9.md 读书/ΑΒΓ.MD", "x.md", target));

    [Fact]
    public void 几个都合适就都列出来_近的在前()
    {
        const string files = "a/茶.md b/c/茶.md b/茶.md b/d/笔记.md";
        Assert.Equal("b/茶.md|b/c/茶.md|a/茶.md", Go(files, "b/d/笔记.md", "茶"));
        Assert.Equal("b/c/茶.md", Go(files, "b/d/笔记.md", "c/茶"));
    }

    [Fact]
    public void 别名排在最后()
    {
        var files = new Catalog(["读书/茶经.md", "水.md"]);
        files.AddAlias("茶之为书", "读书/茶经.md");
        files.AddAlias("TCP/IP", "水.md");
        files.AddAlias("水", "读书/茶经.md");
        Assert.Equal(["读书/茶经.md"], Go("茶之为书"));
        Assert.Equal(["水.md"], Go("tcp/ip"));
        // 真名优先。
        Assert.Equal(["水.md"], Go("水"));
        files.AddAlias("茶之为书", "水.md");
        Assert.Equal(["水.md", "读书/茶经.md"], Go("茶之为书"));
        // 拿掉一篇，它的别名也没了；真名没了才轮到别名。
        files.Remove("水.md");
        Assert.Equal(["读书/茶经.md"], Go("茶之为书"));
        Assert.Empty(Go("tcp/ip"));
        Assert.Equal(["读书/茶经.md"], Go("水"));

        IEnumerable<string> Go(string target) => Links.Resolve(target, "x.md", files);
    }

    [Theory]
    [InlineData("C%23", "C#.md"), InlineData("100%25", "100%25.md"), InlineData("%FF%zz", "")]
    public void 编码过的双链(string target, string want) => Assert.Equal(want, Go("C#.md 100%25.md a.md", "x.md", target));

    [Fact]
    public void 奇怪的目标只是找不到()
    {
        const string files = "a/b.md x.md";
        foreach (var target in (string[])["/", "./", "..", ".", "a/", "a/.", "//", "\\", "a/..", "\0", "\x7F", "%", "[[", "a/../..", "b.md/..", "\uD800", "长".Repeat(5000)])
        {
            Assert.True(Go(files, "a/b.md", target).Length == 0, target.Show());
        }
        Assert.Equal("a/b.md", Go(files, "x.md", "a//b.md"));
    }

    [Fact]
    public void 光看写法就知道要去的位置()
    {
        Assert.Equal(["a/茶.md", "茶.md"], Links.Places("茶.md", "a/笔记.md"));
        Assert.Equal(["图/一 张.png"], Links.Places("../图/一 张.png", "a/笔记.md"));
        Assert.Equal(["图/a%20b.png", "图/a b.png"], Links.Places("/图/a%20b.png", "a/笔记.md"));
        Assert.Equal(["茶.md"], Links.Places("茶.md", "笔记.md"));
        Assert.Empty(Links.Places("../茶.md", "笔记.md"));
    }

    [Fact]
    public void 图片的引用()
    {
        Assert.Equal("../../图/a.png", Links.Relative("图/a.png", "读书/唐代/茶.md"));
        Assert.Equal("图/a.png", Links.Relative("读书/图/a.png", "读书/茶.md"));
        Assert.Equal("图/一%20张(1)%2520%23%3F.png", Links.Destination("图/一 张(1)%20#?.png", "茶.md"));
        Assert.Equal("a%28b.png", Links.Destination("a(b.png", "茶.md"));
        // 不然会被当成网址。
        Assert.Equal("./note:1.md", Links.Destination("note:1.md", "茶.md"));
        Assert.Equal("![](../手写/一%20张.svg)", Links.Picture("手写/一 张.svg", "读书/茶.md"));
        Assert.Equal("![先\\[温\\]\\*杯\\* 再投茶](a.png)", Links.Picture("a.png", "茶.md", "先[温]*杯*\n再投茶"));
        foreach (var goal in (string[])["图/一 张(1)%20#?.png", "a`$|<b>.png", "it's \"x\".png", "a&amp;b.png"])
        {
            var link = Assert.Single(Analysis.Analyze(Links.Picture(goal, "读书/茶.md", "*甲* [乙]")).Links);
            Assert.Equal(("../" + goal, "*甲* [乙]"), (link.Target, link.Label));
        }
    }

    [Theory]
    [InlineData("小结", 1), InlineData("小结-1", 3), InlineData("C# 入门", 2), InlineData("小结#小结", 3), InlineData("小-结", 4), InlineData("没有", null), InlineData("", null)]
    public void 井号后面找标题(string anchor, int? want) =>
        Assert.Equal(want, Links.Heading(anchor, Analysis.Analyze("# 二章\n\n## 小结\n\n# C# 入门\n\n## 小结\n\n## 小 结\n").Headings));
}
