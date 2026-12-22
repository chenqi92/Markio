using Markio.Text;

namespace Markio.Tests.Text;

/// <summary>固定种子的随机数，出了错能原样再来一遍。</summary>
internal sealed class Dice(ulong seed)
{
    private ulong state = seed;

    /// <summary>能改变后面意思的写法多放几个。</summary>
    private static readonly string[] Pieces =
    [
        "茶", "茶", "水😀", " ", "\n", "\n", "\n", "\n\n", "\n\n", "\r\n", "\r", "**", "*", "==", "~~", "`", "```", "```\n", "~~~",
        "$", "$$", "$$\n", "\n$$\n", "# ", "## ", "> ", "> ", "- ", "- ", "  ", "1. ", "2. ", "- [ ] ", "[x] ", "[", "]", "(", ")", "[[", "]]",
        "|", "![", "#标签", "\\", "---\n", "---\n", "===\n", "    ", "\t", "<b>", "<div>\n", "<!--", "-->", "https://a.cn", "[^1]", "[^1]: ",
        "> [!tip] ", "| a | b |\n|---|---|\n", "a: b\n", "title: 茶\n", "[甲]", "[甲]: x.md\n", "[甲]: y.md 't'\n", "```server\n", "\u200D", "\u3000",
        "a\n", "正文\n", "x@y.cn", "\u0301", "\U0001F468\u200D\U0001F469",
    ];

    /// <summary>两头都算。</summary>
    public int Roll(int from, int to) => from + (int)(Next() % (ulong)(to - from + 1));

    public bool Chance(double odds) => Next() / (double)ulong.MaxValue < odds;

    /// <summary>随便拼一段。</summary>
    public string Scramble(int most) => string.Concat(Enumerable.Range(0, Roll(0, most)).Select(_ => Pieces[Roll(0, Pieces.Length - 1)]));

    /// <summary>从 <paramref name="from"/> 到 <paramref name="to"/> 里挑一个不切开字的位置。</summary>
    public int Edge(string text, int from = 0, int? to = null)
    {
        while (true)
        {
            var at = Roll(from, Math.Min(to ?? text.Length, text.Length));
            if (at == text.Length || !char.IsLowSurrogate(text[at])) return at;
        }
    }

    /// <summary>选中的一段，<paramref name="odds"/> 的机会只是一个光标。</summary>
    public Span Select(string text, double odds)
    {
        var one = Edge(text);
        var other = Chance(odds) ? one : Edge(text);
        return new Span(Math.Min(one, other), Math.Max(one, other));
    }

    private ulong Next()
    {
        state += 0x9E37_79B9_7F4A_7C15;
        var z = state;
        z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9;
        z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EB;
        return z ^ (z >> 31);
    }
}
