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
    public void 只发其中一段的_也照整篇来认()
    {
        var pgp = "前\n\n-----BEGIN PGP PRI" + "VATE KEY BLOCK-----\n\nlQdGBF+abc/def\n=abcd\n-----END PGP PRI" + "VATE KEY BLOCK-----\n\n后\n";
        var from = pgp.IndexOf("lQdG", StringComparison.Ordinal);
        var cleaned = Cleaned.Of(pgp, new Span(from, pgp.Length));
        Assert.Equal((Cleaned.Key + "\n\n后\n", 1), (cleaned.Text, cleaned.Count));
        Assert.Equal(Cleaned.Key, Cleaned.Of(pgp, new Span(from, from + 5)).Text);
        Assert.Equal(Cleaned.Key, Cleaned.Of("密码：abc12345", new Span(3, 11)).Text);
        // 选到一半的也算，前后两处各是各的。
        Assert.Equal((Cleaned.Key + "\n口令：" + Cleaned.Key, 2), Cleaned.Of("密码：abc12345\n口令：xyz98765", new Span(5, 18)) is var both ? (both.Text, both.Count) : default);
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
    [InlineData("https://example.com/?token=AbCdEfGh1234567890IjKlMnOpQrStUvWx", "https://example.com/?token=［像是密钥，没有发送］")]
    public void 什么算密钥(string text, string? want) => Assert.Equal(want ?? text, Cleaned.Of(text).Text);

    [Fact]
    public void 换回原样_对不上号就不换()
    {
        var cleaned = Cleaned.Of($"用 {Key} 去连，密码：abc12345\n");
        Assert.Equal(2, cleaned.Count);
        var numbered = cleaned.Numbered();
        Assert.Equal(($"用 {Mark(1)} 去连，密码：{Mark(2)}\n", 2), (numbered.Text, numbered.Count));
        // 换了先后也各回各的位置，不编号的不知道是哪一个。
        Assert.Equal($"密码：abc12345，请用 {Key} 连接", numbered.Restore($"密码：{Mark(2)}，请用 {Mark(1)} 连接"));
        foreach (var bad in (string[])[$"请用 {Cleaned.Key} 连接，密码：{Cleaned.Key}", $"{Mark(1)}{Mark(1)}", $"{Mark(1)}{Mark(2)}{Mark(3)}", $"{Mark(1)}［这里有一段账号信息 2，没有发送］"])
        {
            Assert.Null(numbered.Restore(bad));
            Assert.Null(numbered.Restore(bad, isWhole: false));
        }
        // 少了的不能换掉原文，放在后面可以。
        Assert.Equal((null, "密码：abc12345"), (numbered.Restore($"密码：{Mark(2)}"), numbered.Restore($"密码：{Mark(2)}", isWhole: false)));
        Assert.Null(numbered.Restore("都没了"));
        Assert.Equal("随便", Cleaned.Of("平常的").Restore("随便"));
        // 什么都没藏，它自己写出来的占位字不能进笔记；原文本来就写着的不管。
        Assert.Null(Cleaned.Of("平常的").Restore(Cleaned.Key));
        Assert.Equal(Cleaned.Key, Cleaned.Of($"说的是{Cleaned.Key}").Restore(Cleaned.Key));

        static string Mark(int at) => $"［像是密钥 {at}，没有发送］";
    }

    [Fact]
    public void 掐头去尾_换掉的还对得上()
    {
        var text = Cleaned.Of("密码：aaa11111\n中间\n口令：bbb22222\n");
        Assert.Equal(("密码：［像是密钥，没有发送］\n中间\n口令：［像是密钥，没有发送］\n", 2), (text.Text, text.Count));
        // 占位的字不从中间切开。
        foreach (var at in (int[])[4, 10, 13]) Assert.Equal(("密码：", 0), (text.Head(at).Text, text.Head(at).Count));
        Assert.Equal(("密码：" + Cleaned.Key, 1), (text.Head(14).Text, text.Head(14).Count));
        foreach (var at in (int[])[4, 13, 14]) Assert.Equal(("\n中间\n口令：" + Cleaned.Key + "\n", 1), (text.Tail(at).Text, text.Tail(at).Count));
        Assert.Equal("只剩bbb22222", text.Tail(17).Restore($"只剩{Cleaned.Key}"));
        var both = Cleaned.Join("——", [text.Head(14), text.Tail(17)]) + text.Tail(17);
        Assert.Equal((3, "bbb22222、aaa11111、bbb22222"), (both.Count, both.Numbered().Restore("［像是密钥 3，没有发送］、［像是密钥 1，没有发送］、［像是密钥 2，没有发送］")));
        Assert.True(text.Head(14).Tail(3).IsBare);
        Assert.False(text.IsBare);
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
    [InlineData("三种茶：绿茶", "以下三种茶：\n绿茶", "以下三种茶：\n绿茶"), InlineData("会议总结\n茶", "以下是会议总结：\n茶", "以下是会议总结：\n茶"), InlineData("好的茶有三种", "好的茶叶有三种：\n绿茶", "好的茶叶有三种：\n绿茶")]
    [InlineData("好的！\n明天来", "好的。\n明天到", "好的。\n明天到"), InlineData("水温", "**译文如下：**\nWater", "Water"), InlineData("水温", "Sure! Here’s a more polished version:\n水温八十五度", "水温八十五度")]
    [InlineData("~~~\na\n~~~", "```\nb\n```", "```\nb\n```"), InlineData(" \n ", "茶", " \n 茶"), InlineData(" 茶 ", "", "")]
    public void 多说的去掉(string before, string text, string want) => Assert.Equal(want, Tidied.Of(text, before));

    [Theory]
    [InlineData("怎么导出 PDF", true), InlineData("水温多少度？", true), InlineData("谁负责上线", true), InlineData("how to export", true), InlineData("支持暗色吗", true)]
    [InlineData("部署手册", false), InlineData("茶", false), InlineData("吗", false), InlineData("export pdf", false), InlineData("#项目/甲", false), InlineData("", false)]
    public void 像不像问话(string words, bool want) => Assert.Equal(want, Question.Is(words));
}
