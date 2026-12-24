using System.Text.RegularExpressions;

namespace Markio.Chat;

/// <summary>换掉原文之前，把模型多说的去掉：开场白、包在外面的围栏和引号、头尾的空行。</summary>
public static partial class Tidied
{
    /// <param name="before">原来那一段。它自己就这么写的，不去。</param>
    public static string Of(string text, string before)
    {
        var words = Bare(text.Replace("\r\n", "\n"));
        var line = words.Split('\n')[0];
        if (line.Length < words.Length && Opening().IsMatch(line) && !before.TrimStart().StartsWith(line, StringComparison.Ordinal) && Bare(words[line.Length..]) is { Length: > 0 } rest) words = rest;
        if (!before.TrimStart().StartsWith("```", StringComparison.Ordinal) && Fenced(words) is { } inside) words = Bare(inside);
        foreach (var (open, close) in ((char, char)[])[('“', '”'), ('"', '"'), ('「', '」'), ('『', '』')])
        {
            if (words.Length < 3 || words[0] != open || words[^1] != close || before.TrimStart() is [var first, ..] && first == open) continue;
            // 里面还有的，是两句各有各的引号，不是整个包着。
            if (words.AsSpan(1, words.Length - 2).IndexOfAny(open, close) < 0) words = words[1..^1];
        }
        // 原来那一段末尾空着的几行补回来，和后面的不会连到一起。
        return words + before[before.TrimEnd('\n', '\r', ' ', '\t').Length..].TrimStart(' ', '\t');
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

    [GeneratedRegex("""
        ^(?:(?:好的|好|当然|当然可以|没问题|可以|明白|收到|以下|下面|这是|如下|根据|按照|改写后|修改后|翻译如下|译文|结果)[^\n]{0,40}[:：]
          |(?:好的|当然可以|当然|没问题|明白了?|收到)[。！!，,.~～]?
          |(?:here\s|here's|here’s|sure|certainly|of\scourse|okay|ok\b|below\sis|the\sfollowing)[^\n]{0,90}[:：]
          |(?:sure|certainly|of\scourse|okay)[!.,]?)\s*$
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase)]
    private static partial Regex Opening();
}
