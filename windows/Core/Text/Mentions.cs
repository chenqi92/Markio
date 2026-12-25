using System.Text;

namespace Markio.Text;

/// <summary>
/// 没连上的提及：正文里提到了某篇标题或别名、又没写成链接的地方，可逐处或全部连成双链。
/// 规则和用例在 <c>dialect/mention.json</c>。
/// </summary>
public static class Mentions
{
    public sealed record Hit(Span Range, Span LineRange, string Matched, string MarkedLine);

    public static List<Hit> Find(string text, string title, IReadOnlyList<string>? aliases = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var terms = (new[] { title }.Concat(aliases ?? []))
            .Select(s => s.Trim())
            .Where(s => IsSearchableName(s) && seen.Add(s))
            .OrderByDescending(s => s.Length)
            .ToList();
        if (terms.Count == 0) return [];

        var excluded = ExcludedRanges(text);
        bool IsExcluded(Span span)
        {
            foreach (var r in excluded)
            {
                if (r.End <= span.Start) continue;
                if (r.Start >= span.End) break;
                return true;
            }
            return false;
        }

        var specs = terms.Select(term =>
        {
            var runes = term.EnumerateRunes().ToArray();
            return (Raw: term, StartsLatin: IsLatinWordScalar(runes[0].Value), EndsLatin: IsLatinWordScalar(runes[^1].Value));
        }).ToList();

        var hits = new List<Hit>();
        var lineStart = 0;
        while (lineStart < text.Length)
        {
            var lineEnd = lineStart;
            while (lineEnd < text.Length && text[lineEnd] is not ('\n' or '\r')) lineEnd++;
            var lineRange = new Span(lineStart, lineEnd);

            var pos = lineStart;
            while (pos < lineEnd)
            {
                if (IsExcluded(new Span(pos, pos + 1))) { pos++; continue; }
                Span? matchedHere = null;
                foreach (var candidate in specs)
                {
                    var len = candidate.Raw.Length;
                    if (pos + len > lineEnd) continue;
                    var span = new Span(pos, pos + len);
                    if (IsExcluded(span)) continue;
                    if (!text.AsSpan(pos, len).Equals(candidate.Raw.AsSpan(), StringComparison.OrdinalIgnoreCase)) continue;
                    if (candidate.StartsLatin && ScalarBefore(text, pos) is { } prev && IsLatinWordScalar(prev)) continue;
                    if (candidate.EndsLatin && ScalarAt(text, pos + len) is { } next && IsLatinWordScalar(next)) continue;
                    matchedHere = span;
                    break;
                }
                if (matchedHere is { } m)
                {
                    var matchedText = text[m.Start..m.End];
                    var before = text[lineStart..m.Start];
                    var after = text[m.End..lineEnd];
                    hits.Add(new Hit(m, lineRange, matchedText, $"{before}‹{matchedText}›{after}"));
                    pos = m.End;
                }
                else
                {
                    pos += Rune.TryGetRuneAt(text, pos, out var r) ? r.Utf16SequenceLength : 1;
                }
            }

            lineStart = lineEnd;
            if (lineStart < text.Length && text[lineStart] == '\r') lineStart++;
            if (lineStart < text.Length && text[lineStart] == '\n') lineStart++;
        }
        return hits;
    }

    public static string? Link(string text, int at, string title, IReadOnlyList<string>? aliases = null)
    {
        var all = Find(text, title, aliases);
        if (at < 0 || at >= all.Count) return null;
        return ApplyLinks([all[at]], text, title);
    }

    public static string? LinkAll(string text, string title, IReadOnlyList<string>? aliases = null)
    {
        var all = Find(text, title, aliases);
        return all.Count == 0 ? null : ApplyLinks(all, text, title);
    }

    private static string ApplyLinks(IReadOnlyList<Hit> targets, string text, string title)
    {
        var tableBlocks = Analysis.Analyze(text).Blocks.Where(b => b.Kind == BlockKind.Table).Select(b => b.Range).ToList();
        bool IsInTable(Span range) => tableBlocks.Any(t => range.Start >= t.Start && range.End <= t.End);

        var sb = new StringBuilder(text.Length + targets.Count * 8);
        var cursor = 0;
        foreach (var hit in targets.OrderBy(h => h.Range.Start))
        {
            sb.Append(text, cursor, hit.Range.Start - cursor);
            if (hit.Matched == title)
            {
                sb.Append("[[").Append(title).Append("]]");
            }
            else
            {
                var sep = IsInTable(hit.Range) ? "\\|" : "|";
                sb.Append("[[").Append(title).Append(sep).Append(hit.Matched).Append("]]");
            }
            cursor = hit.Range.End;
        }
        sb.Append(text, cursor, text.Length - cursor);
        return sb.ToString();
    }

    private static bool IsSearchableName(string name)
    {
        if (name.Length == 0) return false;
        var runes = name.EnumerateRunes().ToArray();
        var hasCjk = runes.Any(r => IsCjkScalar(r.Value));
        return hasCjk ? runes.Length >= 2 : runes.Length >= 3;
    }

    private static bool IsCjkScalar(int cp) =>
        cp is (>= 0x3400 and <= 0x4DBF)
            or (>= 0x4E00 and <= 0x9FFF)
            or (>= 0xF900 and <= 0xFAFF)
            or (>= 0x20000 and <= 0x2FA1F)
            or (>= 0x3040 and <= 0x30FF)
            or (>= 0xAC00 and <= 0xD7AF);

    private static bool IsLatinWordScalar(int cp) =>
        !IsCjkScalar(cp) && (Rune.IsValid(cp) && (Rune.IsLetterOrDigit(new Rune(cp)) || cp == '_'));

    private static List<Span> ExcludedRanges(string text)
    {
        var analysis = Analysis.Analyze(text);
        var ranges = new List<Span>();
        if (analysis.Front is { } front) ranges.Add(new Span(0, Math.Min(text.Length, front.Range.End + 1)));
        foreach (var block in analysis.Blocks)
        {
            if (block.Kind is BlockKind.Code or BlockKind.Credential or BlockKind.Math or BlockKind.Diagram or BlockKind.Html)
                ranges.Add(block.Range);
        }
        foreach (var link in analysis.Links) ranges.Add(link.Range);

        var preMerged = Merge(ranges);
        var i = 0;
        while (i < text.Length)
        {
            var hit = preMerged.FirstOrDefault(r => !r.IsEmpty && i >= r.Start && i < r.End);
            if (!hit.IsEmpty) { i = hit.End; continue; }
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
                if (found >= 0) { ranges.Add(new Span(i, found)); i = found; continue; }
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
                if (found >= 0) { ranges.Add(new Span(i, found)); i = found; continue; }
            }
            if (u == '<')
            {
                var close = i + 1;
                while (close < text.Length && text[close] is not ('\n' or '\r' or '>')) close++;
                if (close < text.Length && text[close] == '>')
                {
                    var inner = text[(i + 1)..close];
                    if (inner.Contains("://", StringComparison.Ordinal) || inner.StartsWith("mailto:", StringComparison.Ordinal))
                    {
                        ranges.Add(new Span(i, close + 1));
                        i = close + 1;
                        continue;
                    }
                }
            }
            i++;
        }
        return Merge(ranges);
    }

    private static List<Span> Merge(List<Span> ranges)
    {
        var sorted = ranges.Where(r => !r.IsEmpty).OrderBy(r => r.Start).ToList();
        var outList = new List<Span>(sorted.Count);
        foreach (var r in sorted)
        {
            if (outList.Count > 0 && r.Start <= outList[^1].End)
                outList[^1] = new Span(outList[^1].Start, Math.Max(outList[^1].End, r.End));
            else outList.Add(r);
        }
        return outList;
    }

    private static int? ScalarAt(string text, int index) =>
        (uint)index < (uint)text.Length && Rune.TryGetRuneAt(text, index, out var r) ? r.Value : null;

    private static int? ScalarBefore(string text, int index)
    {
        if (index <= 0 || index > text.Length) return null;
        if (index >= 2 && char.IsLowSurrogate(text[index - 1]) && char.IsHighSurrogate(text[index - 2]))
            return char.ConvertToUtf32(text[index - 2], text[index - 1]);
        return text[index - 1];
    }
}
