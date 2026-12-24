namespace Markio.Chat;

/// <summary>
/// 很长的回答裁成几张来摆：接着往外说的时候只有最后一张要重排，滚远了的几张也能单独拆掉。
/// 只在空行后面、新的一段或一节开头裁，围栏、列表、引用、表格中间不裁。前面裁好的，后面再来多少字也不变。
/// </summary>
public static class Leaves
{
    /// <summary>够这么长了，碰到标题就裁；再长一点，碰到平常的一段也裁。</summary>
    private const int Enough = 1500, Plenty = 2500;

    /// <summary>接起来就是原文，一个字不多不少。</summary>
    public static IReadOnlyList<string> Of(string text)
    {
        if (text.Length <= Enough) return [text];
        var (leaves, from, fence, isBlank) = (new List<string>(), 0, (Mark: '\0', Length: 0), false);
        for (var at = 0; at < text.Length;)
        {
            var stop = text.IndexOf('\n', at);
            // 最后一行还没写完，看不出是什么，先不动它。
            if (stop < 0) break;
            var line = text.AsSpan(at, stop - at).TrimEnd('\r');
            if (fence.Mark == '\0' && isBlank && at - from >= Enough && Begins(line, at - from >= Plenty))
            {
                leaves.Add(text[from..at]);
                from = at;
            }
            fence = Fence(line, fence);
            isBlank = line.IsWhiteSpace();
            at = stop + 1;
        }
        leaves.Add(text[from..]);
        return leaves;
    }

    private static bool Begins(ReadOnlySpan<char> line, bool canBePlain)
    {
        if (line.IsWhiteSpace()) return false;
        if (line[0] == '#') return true;
        // 缩进的、列表、引用、表格、公式、链接的地址，都可能连着上面。
        return canBePlain && line[0] is not (' ' or '\t' or '-' or '*' or '+' or '>' or '|' or '[' or '$' or '<' or '=') && !char.IsAsciiDigit(line[0]);
    }

    private static (char, int) Fence(ReadOnlySpan<char> line, (char Mark, int Length) now)
    {
        var bare = line.TrimStart();
        if (bare.Length < 3 || bare[0] is not ('`' or '~')) return now;
        var run = bare.Length - bare.TrimStart(bare[0]).Length;
        if (now.Mark == '\0') return run >= 3 && !(bare[0] == '`' && bare[run..].Contains('`')) ? (bare[0], run) : now;
        return bare[0] == now.Mark && run >= now.Length && bare[run..].IsWhiteSpace() ? default : now;
    }
}
