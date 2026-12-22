using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class EditTests
{
    private static TextEdit Edit(int start, int end, string text) => new(new Span(start, end), text);

    private static void Refuses(EditFailure failure, Action change) => Assert.Equal(failure, Assert.Throws<EditException>(change).Failure);

    [Fact]
    public void 几处一起改_顺序不限()
    {
        Assert.Equal("ab二c", Edits.Apply([Edit(2, 3, "c"), Edit(0, 1, ""), Edit(1, 1, "a"), Edit(1, 1, "b")], "一二三"));
        Assert.Equal("一二三", Edits.Apply([], "一二三"));
        Assert.Equal("一二三!", Edits.Apply([Edit(3, 3, "!")], "一二三"));
        // 紧挨着不算重叠。
        Assert.Equal("xy三", Edits.Apply([Edit(0, 1, "x"), Edit(1, 2, "y")], "一二三"));
    }

    [Fact]
    public void 位置不对的一处也不改()
    {
        foreach (var bad in (TextEdit[][])[
            [Edit(0, 5, "")], [Edit(6, 6, "")], [Edit(-1, 0, "")], [Edit(0, 2, "")], [Edit(2, 3, "")], [Edit(0, 3, "a"), Edit(1, 4, "b")], [Edit(0, 3, "a"), Edit(1, 1, "b")],
            [Edit(3, 1, "")],
        ]) Refuses(EditFailure.Invalid, () => Edits.Apply(bad, "一😀三"));
    }

    [Fact]
    public void 勾选只改一个字()
    {
        const string text = "- [ ] 一\r\n- [X] 二\r\n";
        var tasks = Analysis.Analyze(text).Tasks;
        Assert.Equal([Edit(3, 4, "x")], Edits.SetTask(tasks[0], true, text));
        Assert.Empty(Edits.SetTask(tasks[0], false, text));
        // 大写的 X 也是勾上了。
        Assert.Empty(Edits.SetTask(tasks[1], true, text));
        Assert.Equal("- [ ] 一\r\n- [ ] 二\r\n", Edits.Apply(Edits.SetTask(tasks[1], false, text), text));
    }

    [Fact]
    public void 拿旧的结果去改新的文字要报冲突()
    {
        var old = Analysis.Analyze("- [ ] 一 [[茶]]");
        foreach (var newer in (string[])["新加一行\n- [ ] 一", "- [", "", "- 「 」"]) Refuses(EditFailure.Stale, () => Edits.SetTask(old.Tasks[0], true, newer));
        Refuses(EditFailure.Stale, () => Edits.SetTarget(old.Links[0], "水", "短"));
    }

    private const string Url = "https://a.com/x#top";

    [Theory]
    [InlineData("见 [[茶#源|经]]。", "读书/水", "见 [[读书/水#源|经]]。")]
    [InlineData("[[#源]]", "水", "[[水#源]]")]
    [InlineData("[x](<a b.md> 't')", "c d.md", "[x](<c d.md> 't')")]
    [InlineData("[x]()", "水.md", "[x](水.md)")]
    [InlineData("[x](tea.md)", "茶 经.md", "[x](茶%20经.md)")]
    [InlineData("[x](%E8%8C%B6.md#a)", "水 a.md", "[x](%E6%B0%B4%20a.md#a)")]
    [InlineData("[x](y.md)", "a&copy;b.md", "[x](a&amp;copy;b.md)")]
    [InlineData("[x](y.md)", "a`b$c|d.md", "[x](a%60b%24c%7Cd.md)")]
    [InlineData("![[图.png|300]]", "图/二.png", "![[图/二.png|300]]")]
    [InlineData("[a][r] [b][r]\n\n[r]: x.md", "y.md", "[a][r] [b][r]\n\n[r]: y.md")]
    [InlineData("[[a#b|c]]", "茶 100%25 (1)", "[[茶 100%25 (1)#b|c]]")]
    [InlineData("[[a]]", "C# 100%25", "[[C%23 100%2525]]")]
    [InlineData("[[a]]", "a|b [c] ", "[[a%7Cb %5Bc%5D%20]]")]
    [InlineData("<img src='a.png'>", "it's \"a\".png", "<img src='it%27s%20%22a%22.png'>")]
    // 换成网址时，原来的标题是另一篇里的，不留。
    [InlineData("[x](茶.md#源 '题') y", Url, "[x](https://a.com/x#top '题') y")]
    [InlineData("[x](<茶 经.md?a#源 流>) y", Url, "[x](<https://a.com/x#top>) y")]
    [InlineData("[[茶#源|x]] y", Url, "[[https://a.com/x#top|x]] y")]
    [InlineData("<a href=\"茶.md#源\">x</a>", Url, "<a href=\"https://a.com/x#top\">x</a>")]
    [InlineData("<https://a.com/x>", "https://b.com/茶 y", "<https://b.com/%E8%8C%B6%20y>")]
    [InlineData("见 https://a.com/x，好", "https://b.com/茶", "见 https://b.com/%E8%8C%B6，好")]
    public void 改链接目标(string text, string target, string want) =>
        Assert.Equal(want, Edits.Apply(Edits.SetTarget(Analysis.Analyze(text).Links[0], target, text), text));

    [Fact]
    public void 改不了的链接目标要报错()
    {
        const string text = "[x](茶.md) <https://a.com>";
        var links = Analysis.Analyze(text).Links;
        Assert.Empty(Edits.SetTarget(links[0], "茶.md", text));
        foreach (var bad in (string[])["", " ", "a\nb"]) Refuses(EditFailure.Invalid, () => Edits.SetTarget(links[0], bad, text));
        Refuses(EditFailure.Unsupported, () => Edits.SetTarget(links[1], "水.md", text));
    }
}
