using System.Text;

namespace Markio.Text;

/// <summary>
/// 排版视图里打字的帮手：括号和引号配对、选中包裹、跳过收尾、退格成对删除、美元符号公式与可选弯引号。
/// 规则和用例在 <c>dialect/typing.json</c>。
/// </summary>
public static class PageTyping
{
    public sealed record Outcome(string Text, Span Selection);

    private static readonly (string Open, string Close)[] BracketPairs =
    [
        ("(", ")"), ("[", "]"), ("{", "}"),
        ("（", "）"), ("《", "》"), ("「", "」"), ("『", "』"), ("【", "】"), ("〈", "〉"),
        ("“", "”"), ("‘", "’"),
    ];

    private static readonly HashSet<string> DeletePairs =
    [
        "()", "[]", "{}", "（）", "《》", "「」", "『』", "【】", "〈〉",
        "\"\"", "''", "“”", "‘’", "``", "$$",
    ];

    private static readonly HashSet<string> SymmetricWrappers = ["*", "_", "~", "`", "=", "$"];
    private static readonly HashSet<string> AlwaysTriggers =
    [
        "\"", "$",
        "(", ")", "[", "]", "{", "}",
        "（", "）", "《", "》", "「", "」", "『", "』", "【", "】", "〈", "〉",
        "“", "”", "‘", "’",
    ];

    public static bool MayHandleTyping(string input, bool hasSelection, bool smartQuotes)
    {
        if (string.IsNullOrEmpty(input) || input.EnumerateRunes().Count() != 1) return false;
        if (AlwaysTriggers.Contains(input)) return true;
        if (input == "'") return smartQuotes || hasSelection;
        return hasSelection && SymmetricWrappers.Contains(input);
    }

    public static Outcome? Type(string input, string text, Span selection, bool smartQuotes = false)
    {
        if (selection.Start < 0 || selection.End > text.Length || selection.Start > selection.End) return null;
        if (!MayHandleTyping(input, !selection.IsEmpty, smartQuotes)) return null;

        var zone = ContextZone(selection.Start, text);
        if (zone == Zone.Forbidden || IsEscapedByBackslash(text, selection.Start)) return null;

        if (!selection.IsEmpty)
        {
            if (zone == Zone.Math)
            {
                return BracketClose(input, asciiOrCjkOnly: true) is { } mathClose
                    ? WrapSelection(text, selection, input, mathClose)
                    : null;
            }
            var selectedText = text[selection.Start..selection.End];
            if (selectedText.Contains('\n') || selectedText.Contains('\r')) return null;
            if (smartQuotes && input == "\"") return WrapSelection(text, selection, "“", "”");
            if (smartQuotes && input == "'") return WrapSelection(text, selection, "‘", "’");
            if (BracketClose(input, asciiOrCjkOnly: false) is { } close) return WrapSelection(text, selection, input, close);
            if (input is "\"" or "'" || SymmetricWrappers.Contains(input)) return WrapSelection(text, selection, input, input);
            return null;
        }

        var caret = selection.Start;
        var before = CharBefore(text, caret);
        var after = CharAfter(text, caret);

        if (input == "$" && before == "$" && after == "$")
        {
            var beforePrev = caret >= 2 ? CharBefore(text, caret - 1) : null;
            if (beforePrev != "$") return Replace(text, new Span(caret, caret), "$$", 1);
        }

        if (zone == Zone.Math)
        {
            if (BracketClose(input, asciiOrCjkOnly: true) is { } close && (after == "$" || CanPairBefore(after)))
            {
                return Replace(text, new Span(caret, caret), input + close, input.Length);
            }
            if (IsBracketCloser(input) && after == input)
            {
                return new Outcome(text, new Span(caret + input.Length, caret + input.Length));
            }
            return null;
        }

        if (smartQuotes && input == "\"")
        {
            if (after == "”") return new Outcome(text, new Span(caret + 1, caret + 1));
            if (CanPairBefore(after)) return Replace(text, new Span(caret, caret), "“”", 1);
            var mark = before is null || IsWhitespaceOrOpener(before) ? "“" : "”";
            return Replace(text, new Span(caret, caret), mark, 1);
        }
        if (smartQuotes && input == "'")
        {
            if (after == "’") return new Outcome(text, new Span(caret + 1, caret + 1));
            if (before is not null && IsWordScalar(before)) return Replace(text, new Span(caret, caret), "’", 1);
            if (CanPairBefore(after)) return Replace(text, new Span(caret, caret), "‘’", 1);
            return Replace(text, new Span(caret, caret), "’", 1);
        }

        if (IsBracketCloser(input))
        {
            return after == input ? new Outcome(text, new Span(caret + input.Length, caret + input.Length)) : null;
        }

        if (BracketClose(input, asciiOrCjkOnly: false) is { } pairClose)
        {
            return CanPairBefore(after) ? Replace(text, new Span(caret, caret), input + pairClose, input.Length) : null;
        }

        if (input == "$")
        {
            if (after == "$") return new Outcome(text, new Span(caret + 1, caret + 1));
            var allowedBefore = before is null || IsWhitespaceOrOpener(before);
            return allowedBefore && CanPairBefore(after) ? Replace(text, new Span(caret, caret), "$$", 1) : null;
        }

        if (input == "\"")
        {
            if (after == "\"") return new Outcome(text, new Span(caret + 1, caret + 1));
            var allowedBefore = before is null || (!IsAsciiAlphaNum(before) && before != "\"");
            return allowedBefore && CanPairBefore(after) ? Replace(text, new Span(caret, caret), "\"\"", 1) : null;
        }

        return null;
    }

    public static Outcome? Backspace(string text, Span selection)
    {
        if (!selection.IsEmpty) return null;
        var caret = selection.Start;
        if (caret <= 0 || caret >= text.Length) return null;
        if (CharBefore(text, caret) is not { } before || CharAfter(text, caret) is not { } after) return null;
        if (!DeletePairs.Contains(before + after)) return null;
        if (IsEscapedByBackslash(text, caret - before.Length)) return null;
        if (ContextZone(caret, text) == Zone.Forbidden) return null;
        return Replace(text, new Span(caret - before.Length, caret + after.Length), "", 0);
    }

    private enum Zone { Prose, Math, Forbidden }

    private static Zone ContextZone(int offset, string text)
    {
        var analysis = Analysis.Analyze(text);
        if (analysis.Front is { } front && offset >= front.Range.Start && offset <= front.Range.End) return Zone.Forbidden;
        foreach (var block in analysis.Blocks)
        {
            if (offset >= block.Range.Start && offset <= block.Range.End)
            {
                switch (block.Kind)
                {
                    case BlockKind.Code or BlockKind.Credential or BlockKind.Diagram or BlockKind.Html:
                        return Zone.Forbidden;
                    case BlockKind.Math:
                        return Zone.Math;
                }
            }
        }
        foreach (var link in analysis.Links)
        {
            if (link.Kind == LinkKind.Auto && offset > link.Range.Start && offset < link.Range.End) return Zone.Forbidden;
            if (!link.TargetRange.IsEmpty && offset >= link.TargetRange.Start && offset <= link.TargetRange.End) return Zone.Forbidden;
        }

        var lineStart = offset;
        while (lineStart > 0 && text[lineStart - 1] is not ('\n' or '\r')) lineStart--;
        var lineEnd = offset;
        while (lineEnd < text.Length && text[lineEnd] is not ('\n' or '\r')) lineEnd++;

        var i = lineStart;
        while (i < lineEnd)
        {
            var u = text[i];
            if (u == '\\') { i += 2; continue; }
            if (u == '`')
            {
                var ticks = 1;
                while (i + ticks < lineEnd && text[i + ticks] == '`') ticks++;
                var close = i + ticks;
                var foundClose = -1;
                while (close < lineEnd)
                {
                    if (text[close] == '`')
                    {
                        var run = 1;
                        while (close + run < lineEnd && text[close + run] == '`') run++;
                        if (run == ticks) { foundClose = close + run; break; }
                        close += run;
                    }
                    else close++;
                }
                if (foundClose >= 0)
                {
                    if (offset > i && offset < foundClose) return Zone.Forbidden;
                    i = foundClose;
                    continue;
                }
                i += ticks;
                continue;
            }
            if (u == '<')
            {
                var gt = text.IndexOf('>', i + 1);
                if (gt > i && gt < lineEnd)
                {
                    var inside = text[(i + 1)..gt];
                    if (inside.Contains("://", StringComparison.Ordinal) || inside.StartsWith("mailto:", StringComparison.Ordinal))
                    {
                        if (offset > i && offset <= gt) return Zone.Forbidden;
                        i = gt + 1;
                        continue;
                    }
                }
            }
            if (u == '$')
            {
                var dbl = i + 1 < lineEnd && text[i + 1] == '$';
                var step = dbl ? 2 : 1;
                var close = i + step;
                var foundEnd = -1;
                while (close < lineEnd)
                {
                    if (text[close] == '\\') { close += 2; continue; }
                    if (text[close] == '$')
                    {
                        if (dbl)
                        {
                            if (close + 1 < lineEnd && text[close + 1] == '$') { foundEnd = close + 2; break; }
                        }
                        else { foundEnd = close + 1; break; }
                    }
                    close++;
                }
                if (foundEnd >= 0)
                {
                    if (offset >= i + step && offset <= foundEnd - step && foundEnd - step > i + step) return Zone.Math;
                    i = foundEnd;
                    continue;
                }
            }
            i++;
        }
        return Zone.Prose;
    }

    private static bool IsEscapedByBackslash(string text, int offset)
    {
        var count = 0;
        for (var i = offset - 1; i >= 0 && text[i] == '\\'; i--) count++;
        return (count & 1) == 1;
    }

    private static string? BracketClose(string open, bool asciiOrCjkOnly)
    {
        foreach (var (o, c) in BracketPairs)
        {
            if (o == open)
            {
                if (asciiOrCjkOnly && open is "“" or "‘") return null;
                return c;
            }
        }
        return null;
    }

    private static bool IsBracketCloser(string ch) => BracketPairs.Any(p => p.Close == ch);

    private static bool CanPairBefore(string? after)
    {
        if (string.IsNullOrEmpty(after)) return true;
        if (Rune.TryGetRuneAt(after, 0, out var r) && Rune.IsWhiteSpace(r)) return true;
        if (IsBracketCloser(after) || after is "\"" or "'") return true;
        return after.Length == 1 && ",;.:!?，。；：！？、".Contains(after[0]);
    }

    private static bool IsWhitespaceOrOpener(string ch)
    {
        if (ch.Length == 0) return true;
        if (Rune.TryGetRuneAt(ch, 0, out var r) && Rune.IsWhiteSpace(r)) return true;
        return BracketPairs.Any(p => p.Open == ch);
    }

    private static bool IsAsciiAlphaNum(string ch) =>
        ch.Length == 1 && (ch[0] is (>= '0' and <= '9') or (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'));

    private static bool IsWordScalar(string ch) =>
        Rune.TryGetRuneAt(ch, 0, out var r) && (Rune.IsLetterOrDigit(r) || r.Value == '_');

    private static string? CharBefore(string text, int offset)
    {
        if (offset <= 0) return null;
        if (offset >= 2 && char.IsLowSurrogate(text[offset - 1]) && char.IsHighSurrogate(text[offset - 2]))
            return text[(offset - 2)..offset];
        return text[(offset - 1)..offset];
    }

    private static string? CharAfter(string text, int offset)
    {
        if (offset >= text.Length) return null;
        if (offset + 1 < text.Length && char.IsHighSurrogate(text[offset]) && char.IsLowSurrogate(text[offset + 1]))
            return text[offset..(offset + 2)];
        return text[offset..(offset + 1)];
    }

    private static Outcome WrapSelection(string text, Span selection, string open, string close)
    {
        var sb = new StringBuilder(text.Length + open.Length + close.Length);
        sb.Append(text, 0, selection.Start);
        sb.Append(open);
        var selStart = sb.Length;
        sb.Append(text, selection.Start, selection.Length);
        var selEnd = sb.Length;
        sb.Append(close);
        sb.Append(text, selection.End, text.Length - selection.End);
        return new Outcome(sb.ToString(), new Span(selStart, selEnd));
    }

    private static Outcome Replace(string text, Span range, string inserted, int cursorOffsetInInserted)
    {
        var sb = new StringBuilder(text.Length - range.Length + inserted.Length);
        sb.Append(text, 0, range.Start);
        sb.Append(inserted);
        sb.Append(text, range.End, text.Length - range.End);
        var caret = range.Start + cursorOffsetInInserted;
        return new Outcome(sb.ToString(), new Span(caret, caret));
    }
}
