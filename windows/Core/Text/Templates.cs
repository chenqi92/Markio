using System.Globalization;
using System.Text;

namespace Markio.Text;

/// <summary>
/// 模板展开：<c>{{title}}</c>、<c>{{date}}</c>、<c>{{date:...}}</c>、<c>{{time}}</c>、<c>{{weekday}}</c>、<c>{{yesterday}}</c>、<c>{{tomorrow}}</c>、<c>{{folder}}</c>、<c>{{cursor}}</c>。
/// 规则和用例在 <c>dialect/template.json</c>。
/// </summary>
public static class Templates
{
    public readonly record struct Moment(CalendarDay Day, int Hour = 0, int Minute = 0, int Second = 0)
    {
        public static Moment? Parse(string iso)
        {
            var trimmed = iso.Trim();
            var parts = trimmed.Split('T', 2);
            if (CalendarDay.Parse(parts[0]) is not { } day) return null;
            if (parts.Length == 1) return new Moment(day);
            var cols = parts[1].Split(':');
            if (cols.Length < 2 ||
                !int.TryParse(cols[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h is < 0 or > 23 ||
                !int.TryParse(cols[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) || m is < 0 or > 59)
            {
                return null;
            }
            var s = 0;
            if (cols.Length >= 3)
            {
                var digits = new string(cols[2].TakeWhile(char.IsAsciiDigit).ToArray());
                _ = int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out s);
            }
            return new Moment(day, h, m, Math.Clamp(s, 0, 59));
        }

        public static Moment From(DateTimeOffset dt) =>
            new(new CalendarDay(dt.Year, dt.Month, dt.Day), dt.Hour, dt.Minute, dt.Second);
    }

    public sealed record Expanded(string Text, int? Cursor);

    public static Expanded Expand(string template, string title, string folder, Moment now)
    {
        var mathRanges = FindMathSpans(template);
        var sb = new StringBuilder(template.Length + 32);
        int? cursorOffset = null;
        var i = 0;

        while (i < template.Length)
        {
            var skip = mathRanges.FirstOrDefault(r => !r.IsEmpty && i >= r.Start && i < r.End);
            if (!skip.IsEmpty)
            {
                sb.Append(template, i, skip.End - i);
                i = skip.End;
                continue;
            }
            if (template[i] == '\\' && i + 2 < template.Length && template[i + 1] == '{' && template[i + 2] == '{')
            {
                sb.Append("{{");
                i += 3;
                continue;
            }
            if (template[i] == '{' && i + 1 < template.Length && template[i + 1] == '{' && FindClosingBraces(template, i + 2) is { } close)
            {
                var expr = template[(i + 2)..close].Trim();
                if (expr.Equals("cursor", StringComparison.OrdinalIgnoreCase))
                {
                    cursorOffset ??= sb.Length;
                    i = close + 2;
                    continue;
                }
                if (Evaluate(expr, title, folder, now) is { } evaluated)
                {
                    sb.Append(evaluated);
                    i = close + 2;
                    continue;
                }
            }
            sb.Append(template[i]);
            i++;
        }

        return new Expanded(sb.ToString(), cursorOffset);
    }

    private static int? FindClosingBraces(string text, int start)
    {
        for (var p = start; p + 1 < text.Length; p++)
        {
            if (text[p] is '\n' or '\r') return null;
            if (text[p] == '}' && text[p + 1] == '}') return p;
        }
        return null;
    }

    private static string? Evaluate(string expr, string title, string folder, Moment now)
    {
        if (expr.Length == 0) return null;
        switch (expr.ToLowerInvariant())
        {
            case "title": return title;
            case "folder": return folder;
            case "date": return now.Day.Formatted;
            case "time": return string.Create(CultureInfo.InvariantCulture, $"{now.Hour:D2}:{now.Minute:D2}");
            case "weekday": return FullWeekday(now.Day.IsoWeekday);
            case "yesterday": return now.Day.AddingDays(-1).Formatted;
            case "tomorrow": return now.Day.AddingDays(1).Formatted;
        }
        var colon = expr.IndexOf(':');
        if (colon >= 0 && expr[..colon].Trim().Equals("date", StringComparison.OrdinalIgnoreCase))
        {
            return FormatMoment(now, expr[(colon + 1)..].Trim());
        }
        return null;
    }

    public static string FormatMoment(Moment now, string pattern)
    {
        var sb = new StringBuilder(pattern.Length + 16);
        var (isoYear, isoWeek) = now.Day.IsoWeek;
        var i = 0;
        while (i < pattern.Length)
        {
            if (pattern[i] == '[')
            {
                var close = pattern.IndexOf(']', i + 1);
                if (close >= 0)
                {
                    sb.Append(pattern, i + 1, close - (i + 1));
                    i = close + 1;
                    continue;
                }
            }
            if (MatchAt(pattern, i, "YYYY")) { sb.Append(now.Day.Year.ToString("D4", CultureInfo.InvariantCulture)); i += 4; }
            else if (MatchAt(pattern, i, "GGGG")) { sb.Append(isoYear.ToString("D4", CultureInfo.InvariantCulture)); i += 4; }
            else if (MatchAt(pattern, i, "dddd")) { sb.Append(FullWeekday(now.Day.IsoWeekday)); i += 4; }
            else if (MatchAt(pattern, i, "ddd")) { sb.Append(ShortWeekday(now.Day.IsoWeekday)); i += 3; }
            else if (MatchAt(pattern, i, "YY")) { sb.Append((Math.Abs(now.Day.Year) % 100).ToString("D2", CultureInfo.InvariantCulture)); i += 2; }
            else if (MatchAt(pattern, i, "MM")) { sb.Append(now.Day.Month.ToString("D2", CultureInfo.InvariantCulture)); i += 2; }
            else if (MatchAt(pattern, i, "DD")) { sb.Append(now.Day.Day.ToString("D2", CultureInfo.InvariantCulture)); i += 2; }
            else if (MatchAt(pattern, i, "WW")) { sb.Append(isoWeek.ToString("D2", CultureInfo.InvariantCulture)); i += 2; }
            else if (MatchAt(pattern, i, "HH")) { sb.Append(now.Hour.ToString("D2", CultureInfo.InvariantCulture)); i += 2; }
            else if (MatchAt(pattern, i, "mm")) { sb.Append(now.Minute.ToString("D2", CultureInfo.InvariantCulture)); i += 2; }
            else if (MatchAt(pattern, i, "ss")) { sb.Append(now.Second.ToString("D2", CultureInfo.InvariantCulture)); i += 2; }
            else if (pattern[i] == 'M') { sb.Append(now.Day.Month.ToString(CultureInfo.InvariantCulture)); i++; }
            else if (pattern[i] == 'D') { sb.Append(now.Day.Day.ToString(CultureInfo.InvariantCulture)); i++; }
            else if (pattern[i] == 'W') { sb.Append(isoWeek.ToString(CultureInfo.InvariantCulture)); i++; }
            else if (pattern[i] == 'Q') { sb.Append(((now.Day.Month - 1) / 3 + 1).ToString(CultureInfo.InvariantCulture)); i++; }
            else if (pattern[i] == 'H') { sb.Append(now.Hour.ToString(CultureInfo.InvariantCulture)); i++; }
            else if (pattern[i] == 'm') { sb.Append(now.Minute.ToString(CultureInfo.InvariantCulture)); i++; }
            else if (pattern[i] == 's') { sb.Append(now.Second.ToString(CultureInfo.InvariantCulture)); i++; }
            else { sb.Append(pattern[i]); i++; }
        }
        return sb.ToString();
    }

    private static bool MatchAt(string s, int index, string token) =>
        index + token.Length <= s.Length && s.AsSpan(index, token.Length).SequenceEqual(token.AsSpan());

    private static string FullWeekday(int iso) => iso switch
    {
        1 => "星期一",
        2 => "星期二",
        3 => "星期三",
        4 => "星期四",
        5 => "星期五",
        6 => "星期六",
        _ => "星期日",
    };

    private static string ShortWeekday(int iso) => iso switch
    {
        1 => "周一",
        2 => "周二",
        3 => "周三",
        4 => "周四",
        5 => "周五",
        6 => "周六",
        _ => "周日",
    };

    private static List<Span> FindMathSpans(string text)
    {
        var ranges = new List<Span>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '\\') { i += 2; continue; }
            if (text[i] == '$')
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
            i++;
        }
        return ranges;
    }
}
