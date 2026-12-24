using System.Text.RegularExpressions;

namespace Markio.Chat;

/// <summary>换掉原文之前，把模型多说的去掉：开场白、包在外面的围栏和引号、头尾的空行。</summary>
public static partial class Tidied
{
    /// <param name="before">原来那一段。它自己就这么写的，不去；两头的空白、换行照它的。续写的、整篇的没有对着的一段，是空的。</param>
    /// <param name="isAfter">放在后面、不换掉原文的，两头的空白不用补。</param>
    public static string Of(string text, string before, bool isAfter = false)
    {
        var words = Bare(text.Replace("\r\n", "\n"));
        var line = words.Split('\n')[0];
        var start = before.AsSpan().Trim();
        if (line.Length < words.Length && IsOpening(line.Trim(), First(start)) && Bare(words[line.Length..]) is { Length: > 0 } rest) words = rest;
        if (!start.StartsWith("```") && !start.StartsWith("~~~") && Fenced(words) is { } inside) words = Bare(inside);
        foreach (var (open, close) in ((char, char)[])[('“', '”'), ('"', '"'), ('「', '」'), ('『', '』')])
        {
            if (words.Length < 3 || words[0] != open || words[^1] != close || start is [var first, ..] && first == open) continue;
            // 里面还有的，是两句各有各的引号，不是整个包着。
            if (words.AsSpan(1, words.Length - 2).IndexOfAny(open, close) < 0) words = words[1..^1];
        }
        if (isAfter || words.Length == 0) return words;
        // 原来全是空白的，两头是同一处，别补两遍。
        var lead = before.Length - before.AsSpan().TrimStart().Length;
        var tail = Math.Max(lead, before.AsSpan().TrimEnd().Length);
        words = words.Trim();
        return before[..lead] + (before.Contains("\r\n") ? words.Replace("\n", "\r\n") : words) + before[tail..];
    }

    private static string First(ReadOnlySpan<char> text) => (text.IndexOfAny('\r', '\n') is >= 0 and var end ? text[..end] : text).TrimEnd().ToString();

    /// <summary>头一行只是客套话。分不清是不是原文的就留着，多一句好过丢一行。</summary>
    private static bool IsOpening(string line, string first)
    {
        if (first is [.., ':' or '：'] || Opening().IsMatch(first) || Opening().Match(line) is not { Success: true } found) return false;
        // 原文自己就在说“会议总结”，译出来、改出来的头一行说的也是它。
        return found.Groups["kind"].Captures.All(kind => !first.Contains(kind.Value, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>头上的空行、尾上的空白去掉，头一行自己的缩进留着。</summary>
    private static string Bare(string text)
    {
        var from = 0;
        for (var at = 0; at < text.Length && char.IsWhiteSpace(text[at]); at++) if (text[at] == '\n') from = at + 1;
        return text[from..].TrimEnd();
    }

    /// <summary>整个包在一个围栏里，里面没有别的围栏。</summary>
    private static string? Fenced(string words)
    {
        var lines = words.Split('\n');
        if (lines.Length < 3 || !lines[0].StartsWith("```", StringComparison.Ordinal) || lines[^1].Trim() != lines[0][..lines[0].TakeWhile(it => it == '`').Count()]) return null;
        var inside = lines[1..^1];
        return inside.Any(line => line.TrimStart().StartsWith("```", StringComparison.Ordinal)) ? null : string.Join('\n', inside);
    }

    /// <summary>答应一声的，或者说了是“改写”“译文”这些的才算。别的像“以下三种茶：”，是正文。</summary>
    [GeneratedRegex("""
        ^\*{0,2}(?:
           (?:好的?|当然(?:可以)?|没问题|可以|明白了?|收到|sure|certainly|of\scourse|okay|ok)(?:[。！!，,.~～]?|[。！!，,.~～]\s*(?:以下|下面|这是|这里是|here\b|below\b|the\sfollowing)[^\n]{0,90}[:：])
          |(?:以下|下面|这是|这里是|here\s(?:is|are)\b|here['’]s\b|below\s(?:is|are)\b|the\sfollowing\sis\b)[^\n]{0,60}?(?<kind>改写|改好|修改|润色|重写|精简|扩写|续写|翻译|译文|校对|订正|整理|总结|摘要|要点|待办|结果|版本|revised|rewritten|polished|edited|corrected|proofread|translat|summar|version|result)[^\n]{0,40}[:：]
          |(?<kind>改写|修改|润色|精简|扩写|翻译|校对|译文|结果)[后好]?(?:的?(?:内容|文字|版本|结果))?(?:如下)?[:：]
          |(?:根据|按照?)[你您]的要求[^\n]{0,40}[:：]
        )\*{0,2}$
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Opening();
}
