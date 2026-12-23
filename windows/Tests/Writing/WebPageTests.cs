using System.Xml.Linq;
using Markio.Handwriting;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Writing;

/// <summary>拿去打印、存成 PDF 的那一页。</summary>
public class WebPageTests
{
    public static TheoryData<string> Files => [.. Skins.All.Select(it => it.File)];

    private static string Page(string text, string skin = "native", Func<string, Pictures.Sight?>? sight = null) =>
        WebPage.Of("题目 <1>", text, Skins.Named(skin), names => names[0], sight ?? (_ => null));

    /// <summary>正文那一块，当 XML 读，标签没配对就读不出来。</summary>
    private static XElement Body(string page)
    {
        var body = page[page.IndexOf("<main>", StringComparison.Ordinal)..(page.IndexOf("</main>", StringComparison.Ordinal) + 7)];
        return XElement.Parse(System.Text.RegularExpressions.Regex.Replace(body, "<img([^>]*)>", "<img$1/>"), LoadOptions.PreserveWhitespace);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void 每套主题都排得出来(string file)
    {
        const string text = "# 题\n\n字*强调*、**粗**、`码`、==亮==、~~划~~\n\n| 甲 | 乙 |\n|---|--:|\n| 1 | `2` |\n\n> [!warning]\n> 里面\n\n> 外\n> > 里\n\n- [x] 一\n  - 二\n1. 三\n\n```\n码 <b>\n```\n\n---\n";
        var main = Body(Page(text, file));
        foreach (var words in (string[])["题", "强调", "粗", "码 <b>", "注意", "里面", "一", "二", "三"]) Assert.Contains(words, main.Value);
        // 收起来的记号不印。
        foreach (var mark in (string[])["**", "==", "~~", "[x]", "[!", "|", "```", "---"]) Assert.DoesNotContain(mark, main.Value);
        Assert.Equal(2, main.Descendants("tr").Count());
        Assert.Equal(2, main.Descendants("th").Count());
    }

    [Fact]
    public void 原文里的标签只当字印()
    {
        var page = Page("<script>alert(1)</script> \"引号\" & <img src=x onerror=y>\n\n[点](javascript:alert(1)) [网](https://example.com/?a=1&b=\"2\")\n");
        Assert.DoesNotContain("<script", page);
        Assert.DoesNotContain("<img", page);
        Assert.Contains("题目 &lt;1&gt;", page);
        var links = Body(page).Descendants("a").Select(it => it.Attribute("href")!.Value).ToList();
        Assert.All(links, it => Assert.StartsWith("https://", it));
        Assert.Single(links);
    }

    [Fact]
    public void 账号密码不印出来()
    {
        var page = Page("前\n\n```credential 生产\nroot / hunter2\n```\n\n后\n");
        Assert.DoesNotContain("hunter2", page);
        Assert.DoesNotContain("生产", page);
        Assert.Contains("••••", page);
    }

    [Fact]
    public void 图装在页面里_手写照着画()
    {
        byte[] png = [0x89, .. "PNG"u8, 1, 2, 3];
        var ink = new InkFile(100, 60, [new InkStroke(Pen.Ink, [new(10, 20, 0, 3, 3), new(50, 40, 0.1, 3, 3)])]);
        var page = Page("![景](a.png)\n\n![手写](b.svg)\n\n![没有](c.png)\n", sight: it => it switch
        {
            "a.png" => new Pictures.Sight(it, png, 2000, 1000, null),
            "b.svg" => new Pictures.Sight(it, [], 100, 60, ink),
            _ => null,
        });
        Assert.Contains($"data:image/png;base64,{Convert.ToBase64String(png)}", page);
        var main = Body(page);
        Assert.Contains("景", main.Value);
        Assert.Equal(2, main.Descendants("figure").Count());
        Assert.Single(main.Descendants("path"));
    }

    [Fact]
    public void 什么都没有也行()
    {
        Assert.NotNull(Body(Page("")));
        Assert.NotNull(Body(Page("| a |\n|---|\n")));
        Assert.NotNull(Body(Page("---\ntitle: x\n---\n")));
    }
}
