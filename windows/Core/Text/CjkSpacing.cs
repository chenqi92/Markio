using System.Text;

namespace Markio.Text;

/// <summary>
/// 显式“中英文之间加空格”动作：只在用户触发该动作时改，不在存盘时偷偷改。
/// 规则和用例在 <c>dialect/spacing.json</c>。
/// </summary>
public static class CjkSpacing
{
    public static string? Format(string text, Span? range = null)
    {
        var target = range ?? new Span(0, text.Length);
        if (target.Start < 0 || target.End > text.Length || target.IsEmpty) return null;

        var analysis = Analysis.Analyze(text);
        var locked = new List<Span>();
        var codeSpans = new List<Span>();

        if (analysis.Front is { } front)
        {
            locked.Add(new Span(0, Math.Min(text.Length, front.Range.End + 1)));
        }
        foreach (var block in analysis.Blocks)
        {
            if (block.Kind is BlockKind.Code or BlockKind.Credential or BlockKind.Math or BlockKind.Diagram or BlockKind.Html)
            {
                locked.Add(block.Range);
            }
        }
        foreach (var tag in analysis.Tags) locked.Add(tag.Range);
        foreach (var link in analysis.Links)
        {
            switch (link.Kind)
            {
                case LinkKind.Wiki or LinkKind.Embed:
                {
                    if (FindWikiPipe(text, link.Range) is { } barOffset)
                    {
                        locked.Add(new Span(link.Range.Start, barOffset + 1));
                        var closeStart = Math.Max(barOffset + 1, link.Range.End - 2);
                        locked.Add(new Span(closeStart, link.Range.End));
                    }
                    else locked.Add(link.Range);
                    break;
                }
                case LinkKind.Markdown or LinkKind.Image:
                {
                    if (FindMarkdownCloseBracket(text, link.Range) is { } closeBracket)
                        locked.Add(new Span(closeBracket, link.Range.End));
                    else locked.Add(link.Range);
                    break;
                }
                case LinkKind.Auto:
                    locked.Add(link.Range);
                    break;
            }
        }

        ScanInlineCodeAndMath(text, locked, codeSpans, locked);
        var allLocked = MergeRanges([.. locked, .. codeSpans]);

        bool IsLocked(int index)
        {
            var (lo, hi) = (0, allLocked.Count);
            while (lo < hi)
            {
                var mid = (lo + hi) >>> 1;
                if (allLocked[mid].End <= index) lo = mid + 1;
                else if (allLocked[mid].Start > index) hi = mid;
                else return true;
            }
            return false;
        }

        var insertions = new SortedSet<int>();

        foreach (var span in codeSpans)
        {
            if (span.Start >= target.Start && span.Start <= target.End &&
                ScalarBefore(text, span.Start) is { } prev && IsCjkIdeograph(prev))
            {
                insertions.Add(span.Start);
            }
            if (span.End >= target.Start && span.End <= target.End &&
                ScalarAt(text, span.End) is { } next && IsCjkIdeograph(next.Cp))
            {
                insertions.Add(span.End);
            }
        }

        var i = target.Start;
        while (i < target.End)
        {
            if (IsLocked(i)) { i++; continue; }
            if (ScalarAt(text, i) is not var (leftScalar, leftLen)) { i++; continue; }
            var afterLeft = i + leftLen;
            if (afterLeft >= target.End) break;

            var markEnd = afterLeft;
            while (markEnd < target.End && !IsLocked(markEnd) && IsEmphasisMark(text[markEnd])) markEnd++;

            if (markEnd < target.End && !IsLocked(markEnd) && ScalarAt(text, markEnd) is var (rightScalar, _))
            {
                var hasMarks = markEnd > afterLeft;
                if (IsCjkIdeograph(leftScalar) && IsLatinOrDigitStart(rightScalar))
                {
                    insertions.Add(afterLeft);
                }
                else if (IsLatinOrDigitEnd(leftScalar, text, i) && IsCjkIdeograph(rightScalar))
                {
                    insertions.Add(hasMarks ? markEnd : afterLeft);
                }
            }
            i = afterLeft;
        }

        var valid = insertions.Where(pos => pos > 0 && pos < text.Length && text[pos - 1] != ' ' && text[pos] != ' ').ToList();
        if (valid.Count == 0) return null;

        var sb = new StringBuilder(text.Length + valid.Count);
        var cursor = 0;
        foreach (var pos in valid)
        {
            sb.Append(text, cursor, pos - cursor);
            sb.Append(' ');
            cursor = pos;
        }
        sb.Append(text, cursor, text.Length - cursor);
        return sb.ToString();
    }

    private static bool IsEmphasisMark(char ch) => ch is '*' or '_' or '~' or '=';

    private static bool IsCjkIdeograph(int cp) =>
        cp is (>= 0x3400 and <= 0x4DBF)
            or (>= 0x4E00 and <= 0x9FFF)
            or (>= 0xF900 and <= 0xFAFF)
            or (>= 0x20000 and <= 0x2FA1F)
            or (>= 0x3040 and <= 0x309F)
            or (>= 0x30A0 and <= 0x30FF);

    private static bool IsAsciiAlphaNum(int cp) =>
        cp is (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A);

    private static bool IsLatinOrDigitStart(int cp) => IsAsciiAlphaNum(cp);

    private static bool IsLatinOrDigitEnd(int cp, string text, int index)
    {
        if (IsAsciiAlphaNum(cp)) return true;
        if (cp is '%' or '℃' or '°' && ScalarBefore(text, index) is >= 0x30 and <= 0x39) return true;
        return false;
    }

    private static int? FindWikiPipe(string text, Span range)
    {
        for (var i = range.Start; i < range.End; i++)
        {
            if (text[i] == '\\') { i++; continue; }
            if (text[i] == '|') return i;
        }
        return null;
    }

    private static int? FindMarkdownCloseBracket(string text, Span range)
    {
        var depth = 0;
        var i = range.Start;
        if (i < range.End && text[i] == '!') i++;
        for (; i < range.End; i++)
        {
            if (text[i] == '\\') { i++; continue; }
            if (text[i] == '[') depth++;
            else if (text[i] == ']')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return null;
    }

    private static void ScanInlineCodeAndMath(string text, List<Span> existingLocked, List<Span> codeSpans, List<Span> mathSpans)
    {
        var locked = MergeRanges(existingLocked);
        var i = 0;
        while (i < text.Length)
        {
            var skip = locked.FirstOrDefault(r => !r.IsEmpty && i >= r.Start && i < r.End);
            if (!skip.IsEmpty) { i = skip.End; continue; }
            var u = text[i];
            if (u == '\\') { i += 2; continue; }
            if (u == '`')
            {
                var ticks = 1;
                while (i + ticks < text.Length && text[i + ticks] == '`') ticks++;
                var close = i + ticks;
                var found = -1;
                while (close < text.Length && text[close] is not ('\n' or '\r'))
                {
                    if (text[close] == '`')
                    {
                        var run = 1;
                        while (close + run < text.Length && text[close + run] == '`') run++;
                        if (run == ticks) { found = close + run; break; }
                        close += run;
                    }
                    else close++;
                }
                if (found >= 0) { codeSpans.Add(new Span(i, found)); i = found; continue; }
                i += ticks;
                continue;
            }
            if (u == '$')
            {
                var dbl = i + 1 < text.Length && text[i + 1] == '$';
                var step = dbl ? 2 : 1;
                var close = i + step;
                var found = -1;
                while (close < text.Length && (dbl || text[close] is not ('\n' or '\r')))
                {
                    if (text[close] == '\\') { close += 2; continue; }
                    if (text[close] == '$')
                    {
                        if (dbl)
                        {
                            if (close + 1 < text.Length && text[close + 1] == '$') { found = close + 2; break; }
                        }
                        else { found = close + 1; break; }
                    }
                    close++;
                }
                if (found >= 0) { mathSpans.Add(new Span(i, found)); i = found; continue; }
            }
            i++;
        }
    }

    private static List<Span> MergeRanges(IEnumerable<Span> ranges)
    {
        var sorted = ranges.Where(r => !r.IsEmpty).OrderBy(r => r.Start).ToList();
        var merged = new List<Span>(sorted.Count);
        foreach (var r in sorted)
        {
            if (merged.Count > 0 && r.Start <= merged[^1].End)
                merged[^1] = new Span(merged[^1].Start, Math.Max(merged[^1].End, r.End));
            else merged.Add(r);
        }
        return merged;
    }

    private static (int Cp, int Len)? ScalarAt(string text, int index)
    {
        if ((uint)index >= (uint)text.Length) return null;
        if (Rune.TryGetRuneAt(text, index, out var rune)) return (rune.Value, rune.Utf16SequenceLength);
        return (text[index], 1);
    }

    private static int? ScalarBefore(string text, int index)
    {
        if (index <= 0 || index > text.Length) return null;
        if (index >= 2 && char.IsLowSurrogate(text[index - 1]) && char.IsHighSurrogate(text[index - 2]))
            return char.ConvertToUtf32(text[index - 2], text[index - 1]);
        return text[index - 1];
    }
}
