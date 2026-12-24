using Markio.Chat;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Chat;

/// <summary>共用的用例没说到的：从账号块中间选起、换回原样、装不下、去掉多说的。</summary>
public class CleanTests
{
    private const string Doc = "前面\n\n```server\n地址: nas.example\n用户: 小陈\n暗号: 芝麻开门\n```\n\n后面\n";

    /// <summary>假的密钥，拆开写免得被当成泄露。</summary>
    private static readonly string Key = "sk-" + "TestTestTest0123456789";

    [Fact]
    public void 从账号块中间选起_也一个字不漏()
    {
        var from = Doc.IndexOf("用户", StringComparison.Ordinal);
        var cleaned = Cleaned.Of(Doc, new Span(from, Doc.Length));
        Assert.Equal((Cleaned.Account + "\n\n后面\n", 1), (cleaned.Text, cleaned.Count));
        Assert.Equal(Cleaned.Account, Cleaned.Of(Doc, new Span(from, from + 4)).Text);
        Assert.Equal("前面", Cleaned.Of(Doc, new Span(0, 2)).Text);
        Assert.DoesNotContain("芝麻", Cleaned.Of("> - ~~~Conn{1}\n>   暗号: 芝麻开门\n").Text);
    }

    [Fact]
    public void 洗过的再洗一遍_还是那样()
    {
        foreach (var text in (string[])[Doc, $"密码：abc12345 {Key}\nhttps://a:b1c2@x.y/", "-----BEGIN PRIVATE" + " KEY-----\nabc"])
        {
            var once = Cleaned.Of(text);
            Assert.True(once.Count > 0);
            Assert.Equal((once.Text, 0), (Cleaned.Of(once.Text).Text, Cleaned.Of(once.Text).Count));
        }
    }

    [Theory]
    [InlineData("密码是 abc12345，别忘了", "密码是 ［像是密钥，没有发送］，别忘了"), InlineData("密码是 Markdown 写的", null), InlineData("密码：见保险箱里那张纸", null)]
    [InlineData("""{"password": "a b", "名字": "小陈"}""", """{"password": ［像是密钥，没有发送］, "名字": "小陈"}""")]
    [InlineData("**口令**：zhima1", "**口令**：［像是密钥，没有发送］"), InlineData("max_tokens: 4096", null), InlineData("令牌数：不限", null)]
    [InlineData("提交 9f86d081884c7d659a2feaa0c55ad015a3bf4f1b", null), InlineData("图 /img/AbCdEfGh1234567890IjKlMnOpQrStUvWx.png", null)]
    [InlineData("AbCdEfGh1234567890IjKlMnOpQrStUvWx", "［像是密钥，没有发送］"), InlineData("一个_很长的_NameWithoutAnyDigitsAtAllInsideOfIt", null)]
    [InlineData("https://example.com/?token=AbCdEfGh1234567890IjKlMnOpQrStUvWx", null)]
    public void 什么算密钥(string text, string? want) => Assert.Equal(want ?? text, Cleaned.Of(text).Text);

    [Fact]
    public void 换回原样_对不上号就不换()
    {
        var cleaned = Cleaned.Of($"用 {Key} 去连，密码：abc12345\n");
        Assert.Equal(2, cleaned.Count);
        Assert.Equal($"请用 {Key} 连接，密码：abc12345", cleaned.Restore($"请用 {Cleaned.Key} 连接，密码：{Cleaned.Key}"));
        Assert.Null(cleaned.Restore($"请用 {Cleaned.Key} 连接"));
        Assert.Null(cleaned.Restore($"{Cleaned.Key}{Cleaned.Key}{Cleaned.Key}"));
        Assert.Null(cleaned.Restore("都没了"));
        Assert.Equal("随便", Cleaned.Of("平常的").Restore("随便"));
    }

    [Fact]
    public void 装不下的_说得出少了多少字()
    {
        Assert.Equal((1, 1, 2, 3), (Budget.Size("a"), Budget.Size("abcd"), Budget.Size("abcde"), Budget.Size("茶a水")));
        var text = Cleaned.Of(string.Concat(Enumerable.Repeat("一二三四五六七八九\n", 100)));
        var (kept, left) = Budget.Fit(text, 500);
        Assert.True(Budget.Size(kept) <= 500);
        Assert.EndsWith("九\n", kept.Text);
        Assert.Equal(900, Budget.Count(kept.Text) + left);
        Assert.Equal((text, 0), Budget.Fit(text, 5000));
        Assert.Equal((0, 900), (Budget.Fit(text, 0).Kept.Text.Length, Budget.Fit(text, 0).Left));
        // 一个字占两半的不切开。
        Assert.Equal("𠮷", Budget.Fit(Cleaned.Of("𠮷𠮷𠮷"), 1).Kept.Text);
        Assert.Equal((91_750, Budget.Usual), (Budget.Room(131_072), Budget.Room(null)));
    }

    [Theory]
    [InlineData("水温", "好的。\n\n水温八十五度", "水温八十五度"), InlineData("水温", "以下是改写：\n```\n水温八十五度\n```", "水温八十五度"), InlineData("水温", "好的，以下是改写后的内容：", "好的，以下是改写后的内容：")]
    [InlineData("好的，以下是：\n茶", "好的，以下是：\n茶叶", "好的，以下是：\n茶叶"), InlineData("茶", "“茶”和“水”", "“茶”和“水”"), InlineData("- 茶\n\n", "- 茶叶", "- 茶叶\n\n")]
    [InlineData("  - 茶", "\n  - 茶叶\n", "  - 茶叶"), InlineData("茶", "", "")]
    public void 多说的去掉(string before, string text, string want) => Assert.Equal(want, Tidied.Of(text, before));

    [Theory]
    [InlineData("怎么导出 PDF", true), InlineData("水温多少度？", true), InlineData("谁负责上线", true), InlineData("how to export", true), InlineData("支持暗色吗", true)]
    [InlineData("部署手册", false), InlineData("茶", false), InlineData("吗", false), InlineData("export pdf", false), InlineData("#项目/甲", false), InlineData("", false)]
    public void 像不像问话(string words, bool want) => Assert.Equal(want, Question.Is(words));
}
