using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

/// <summary>不能崩，不能慢得等不了，位置不能出界。</summary>
public class ExtremeTests
{
    private const int Many = 20_000;

    [Theory]
    [InlineData(""), InlineData("\n"), InlineData("\r"), InlineData("\r\n"), InlineData("\n\n\n"), InlineData("\uFEFF"), InlineData("\u200B"), InlineData("\u200D\n\u200D")]
    [InlineData("😀"), InlineData("\t"), InlineData(" "), InlineData("-"), InlineData("- "), InlineData(">"), InlineData("#"), InlineData("|"), InlineData("```"), InlineData("$$")]
    [InlineData("["), InlineData("!["), InlineData("[["), InlineData("---"), InlineData("---\n---"), InlineData("- [ ]"), InlineData("- [ ] "), InlineData("[^"), InlineData("[^1]:")]
    [InlineData("\\"), InlineData("&"), InlineData("<"), InlineData("**"), InlineData("=="), InlineData("\0"), InlineData("a\0b"), InlineData("\u0301"), InlineData("\u1160\u11A8")]
    public void 短的(string text) => Check(text);

    /// <summary>编辑器里可能正好删掉一个表情的一半，这时不能崩，文字也不能变。</summary>
    [Fact]
    public void 落单的半个字()
    {
        foreach (var text in (string[])["\uD83D", "\uDE00", "a\uD83D", "**\uDE00**", "[\uD83D](\uDE00)", "---\n\uD83D: \uDE00\n---\n", "#\uD83D", "\uD83D\uD83D\uDE00\uDE00"]) Check(text);
    }

    [Fact]
    public void 套很多层()
    {
        foreach (var (open, close) in ((string, string)[])[
            ("> ", ""), ("- ", ""), ("1. ", ""), ("> - ", ""), ("[", "]"), ("![a ", "](x)"), ("[[", "]]"), ("**", ""), ("*a ", ""), ("==", "=="), ("<b>", ""), ("`", ""), ("(", ")"),
            ("$", ""), ("[a](", ")"), ("~~a", ""), ("\\", ""), ("&", ""), ("<!--", ""), ("|", ""), ("[^", "]"), ("a@", ""), ("https://", ""), ("[a]: ", ""),
        ]) Check(open.Repeat(Many / 4) + "茶" + close.Repeat(Many / 4));
        // 一层套一层也走得完。
        Assert.Equal(Many, Analysis.Analyze("![a ".Repeat(Many) + "](x)".Repeat(Many)).Links.Count);
    }

    [Fact]
    public void 很多行()
    {
        foreach (var line in (string[])[
            "- 茶\n", "> 茶\n", "| a | b |\n|---|---|\n", "# 茶\n", "[a]: b\n", "[^1]: 茶\n", "```\n", "\n", "  - a\n", "a\n---\n", "\r", "$$\n", "* * *\n", "<div>\n",
        ]) Check(line.Repeat(Many / 4));
        Check(string.Concat(Enumerable.Range(0, 300).Select(depth => new string(' ', depth * 2) + "- 茶\n")));
    }

    [Fact]
    public void 十万字一行()
    {
        foreach (var word in (string[])["茶", "a ", "😀", "**茶** ", "`a` ", "[a](b) ", "[[茶]]", "#茶 ", "a@b.cn ", "$x$ ", "==茶==", "\u200D", "_a"])
        {
            Check(word.Repeat(100_000 / word.Length));
        }
    }

    private static void Check(string text)
    {
        var (count, draft) = (text.Length, new Draft(text));
        var lines = draft.Paint(0, Span.At(count)).Lines;
        Assert.Equal(0, lines[0].Range.Start);
        Assert.Equal(count, lines[^1].Range.End);
        var found = Analysis.Analyze(text);
        Assert.All(found.Links, it => Assert.True(it.Range.End <= count));
        Assert.All(found.Blocks, it => Assert.True(it.Range.End <= count));
        // 长的只在中间改一处，不然太慢。
        foreach (var at in count > 1000 ? [count / 2] : (int[])[0, count / 2, count])
        {
            draft.Edit(Span.At(at), "茶");
            draft.Press(TextKey.Enter, Span.At(at));
            draft.Undo();
            draft.Undo();
        }
        Assert.Equal(text, draft.Text);
    }
}
