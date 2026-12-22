using System.Globalization;
using System.Text;
using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

/// <summary>字怎么切、大小写和重音怎么算，几端要一样，也不能跟着系统的区域设置走。</summary>
public class UnicodeTests
{
    [Theory]
    [InlineData("a\u0301b", 2), InlineData("\r\n", 1), InlineData("\n\r", 2), InlineData("👩\u200D👩\u200D👧", 1), InlineData("🇨🇳🇨", 2), InlineData("👍🏽", 1), InlineData("\u1100\u1161\u11A8", 1)]
    [InlineData("각", 1), InlineData("क\u094Dष", 1), InlineData("\u0600a", 1), InlineData("❤\uFE0F", 1), InlineData("a\u200Db", 2), InlineData("ก\u0E33", 1), InlineData("か\u3099", 1)]
    [InlineData("", 0)]
    public void 看上去的一个字(string text, int count)
    {
        var letters = Graphemes.Split(text);
        Assert.Equal(count, letters.Count);
        Assert.Equal(text, string.Concat(letters));
    }

    [Fact]
    public void 落单的半个字自己算一个() => Assert.Equal(["a", "\uDE00", "\uD83D", "b", "\uD83D\u0301"], Graphemes.Split("a\uDE00\uD83Db\uD83D\u0301"));

    /// <summary>找分隔符时只问一个位置，前后有一边是 ASCII，要和整串切开的一样。</summary>
    [Fact]
    public void 单独问一个位置是不是分界()
    {
        var dice = new Dice(21);
        string[] pieces = ["/", "a", "\r", "\n", "\u0301", "\u200D", "👩", "\u0600", "茶", "\uFE0F", "🏽", "\u0E33", "क", "\u094D", "\uD83D", "\u1161"];
        for (var round = 0; round < 20_000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, dice.Roll(1, 6)).Select(_ => pieces[dice.Roll(0, pieces.Length - 1)]));
            var edge = 0;
            var edges = new HashSet<int>([0, .. Graphemes.Split(text).Select(letter => edge += letter.Length)]);
            for (var at = 1; at < text.Length; at++)
            {
                if (text[at - 1] < 128 || text[at] < 128) Assert.True(edges.Contains(at) == Graphemes.IsEdge(text, at), $"{text.Show()} {at}");
            }
        }
    }

    [Theory]
    [InlineData("İIi", "i\u0307ii"), InlineData("ΑΣ", "ας"), InlineData("ẞÉ", "ßé"), InlineData("ＡΩ", "ａω"), InlineData("𐐀", "𐐨"), InlineData("茶Ab1", "茶ab1")]
    public void 小写不跟着区域走(string text, string want) => Assert.Equal(want.Replace('ς', 'σ'), Fold.Lower(text));

    [Fact]
    public void 重音合写拆写是同一个字()
    {
        Assert.True(Fold.Same("Caf\u00E9", "Cafe\u0301"));
        Assert.True(Fold.Same("\uAC01", "\u1100\u1161\u11A8"));
        Assert.True(Fold.Same("\u212B", "\u00C5"));
        Assert.True(Fold.Same("q\u0307\u0323", "q\u0323\u0307"));
        Assert.False(Fold.Same("ﬀ", "ff"));
        Assert.False(Fold.Same("a", "A"));
        Assert.True(Fold.Same(null, null));
        Assert.False(Fold.Same(null, ""));
    }

    /// <summary>自带的表和系统的对一遍。系统的可能旧一点，只比它认得的字。</summary>
    [Fact]
    public void 合写的表和系统的一样()
    {
        // 后面的几个平面全是空的。
        for (var code = 0; code < 0x30000; code++)
        {
            if (code is >= 0xD800 and < 0xE000 or >= 0x3400 and < 0xA000 or >= 0x20000 and < 0x2F800 || CharUnicodeInfo.GetUnicodeCategory(code) == UnicodeCategory.OtherNotAssigned) continue;
            var letter = char.ConvertFromUtf32(code);
            var apart = letter.Normalize(NormalizationForm.FormD);
            // 我们认得、系统还不认得的，没法比。
            if (apart == letter && Fold.Compose(letter) != letter) continue;
            foreach (var text in (string[])[letter, apart, letter + "\u0301", "e" + letter])
            {
                var (got, want) = (Fold.Compose(text), text.Normalize(NormalizationForm.FormC));
                if (got != want) Assert.Fail($"{code:X4} {got.Show()} {want.Show()}");
            }
        }
    }

    /// <summary>土耳其语的 i 没有点，瑞典语的负号不是减号，阿拉伯语的数字和日历都不一样。</summary>
    [Theory]
    [InlineData("tr-TR"), InlineData("sv-SE"), InlineData("ar-SA"), InlineData("fa-IR"), InlineData("th-TH")]
    public void 换了区域结果不变(string name)
    {
        var old = CultureInfo.CurrentCulture;
        var want = Everything();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
            Assert.Equal(want, Everything());
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }

        static string Everything()
        {
            const string text = "---\nI: -1.5\nTAGS: [İI, ı]\n---\n# IiİI -1\n\n[[INFO]] #TIP\n\n> [!TIP] Iı\n\n10. a\n";
            var files = new Catalog(["info.md", "a/İnfo.md"]);
            return string.Join('\n',
                Case.Json(Analysis.Analyze(text), text).ToJsonString(),
                Edits.Apply(Edits.SetField("n", new FrontValue.Number(-1234.5), text), text),
                string.Join(' ', Links.Resolve("INFO", "x.md", files)),
                Links.Retarget("[[INFO]]", "x.md", "info.md", "II.md", files),
                string.Join('\n', new Draft(text).Paint(0, Span.At(5)).Lines.Select(it => it.Kind)),
                new Draft(text).Press(TextKey.Enter, Span.At(text.Length - 1))!.Edits.ToString());
        }
    }
}
