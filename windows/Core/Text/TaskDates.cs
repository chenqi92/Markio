using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Markio.Text;

/// <summary>
/// 待办里的日子与提醒时间：解析、打 <c>@</c> 自然语言补全、按“过了/今天/以后/没定”分组，以及最小改动写回。
/// 规则和用例在 <c>dialect/dates.json</c>。
/// </summary>
public static partial class TaskDates
{
    public enum Bucket
    {
        Over,
        Today,
        Later,
        None,
    }

    public static string CodeOf(Bucket b) => b switch
    {
        Bucket.Over => "over",
        Bucket.Today => "today",
        Bucket.Later => "later",
        _ => "none",
    };

    public sealed record ParsedTask(CalendarDay? Day, string? At, string Show, Span? TokenRange);

    [GeneratedRegex(@"^(.*?)(凌晨|早上|上午|中午|下午|傍晚|晚上)?(\d{1,2})点(?:(半)|(\d{1,2})分?)?$")]
    private static partial Regex ChineseTimeRegex();

    public static ParsedTask Parse(string lineText)
    {
        var bodyStart = FindTaskBodyStart(lineText);
        var bodyEnd = lineText.Length;
        while (bodyEnd > bodyStart && lineText[bodyEnd - 1] is '\n' or '\r') bodyEnd--;
        var body = lineText[bodyStart..bodyEnd];
        var codeSpans = InlineCodeRanges(body);
        bool InCode(int pos) => codeSpans.Any(r => pos >= r.Start && pos < r.End);

        for (var i = 0; i < body.Length; i++)
        {
            if (InCode(i)) continue;
            if (body[i] == '@' && (i == 0 || IsWhitespaceChar(body[i - 1])) &&
                MatchDateAndOptionalTime(body, i, i + 1) is { } atHit)
            {
                return BuildParsed(body, bodyStart, atHit);
            }
            if (i + 1 < body.Length && body[i] == '\uD83D' && body[i + 1] == '\uDCC5' &&
                (i == 0 || IsWhitespaceChar(body[i - 1])))
            {
                var p = i + 2;
                while (p < body.Length && body[p] == ' ') p++;
                if (MatchDateAndOptionalTime(body, i, p) is { } calHit)
                {
                    return BuildParsed(body, bodyStart, calHit);
                }
            }
        }
        return new ParsedTask(null, null, body.Trim(), null);
    }

    private readonly record struct TokenHit(Span Range, CalendarDay Day, string? At);

    private static TokenHit? MatchDateAndOptionalTime(string body, int markerStart, int dateStart)
    {
        if (dateStart + 10 > body.Length) return null;
        if (body[dateStart + 4] != '-' || body[dateStart + 7] != '-') return null;
        ReadOnlySpan<int> digitOffsets = [0, 1, 2, 3, 5, 6, 8, 9];
        foreach (var k in digitOffsets)
        {
            if (body[dateStart + k] is < '0' or > '9') return null;
        }
        if (CalendarDay.Parse(body.Substring(dateStart, 10)) is not { } day) return null;

        var afterDate = dateStart + 10;
        if (afterDate < body.Length && !IsValidBoundaryAfterToken(body, afterDate)) return null;

        var end = afterDate;
        string? parsedTime = null;
        if (afterDate < body.Length && body[afterDate] == ' ')
        {
            var timeStart = afterDate;
            while (timeStart < body.Length && body[timeStart] == ' ') timeStart++;
            if (timeStart + 5 <= body.Length &&
                body[timeStart] is >= '0' and <= '9' && body[timeStart + 1] is >= '0' and <= '9' &&
                body[timeStart + 2] == ':' &&
                body[timeStart + 3] is >= '0' and <= '9' && body[timeStart + 4] is >= '0' and <= '9')
            {
                var afterTime = timeStart + 5;
                if (afterTime == body.Length || IsValidBoundaryAfterToken(body, afterTime))
                {
                    var hh = (body[timeStart] - '0') * 10 + (body[timeStart + 1] - '0');
                    var mm = (body[timeStart + 3] - '0') * 10 + (body[timeStart + 4] - '0');
                    if (hh is >= 0 and <= 23 && mm is >= 0 and <= 59)
                    {
                        parsedTime = string.Create(CultureInfo.InvariantCulture, $"{hh:D2}:{mm:D2}");
                        end = afterTime;
                    }
                }
            }
        }
        return new TokenHit(new Span(markerStart, end), day, parsedTime);
    }

    private static bool IsValidBoundaryAfterToken(string body, int index)
    {
        if (index >= body.Length) return true;
        var ch = body[index];
        if (IsWhitespaceChar(ch)) return true;
        if (ch == '.' && index + 1 < body.Length && IsWordOrHan(body[index + 1])) return false;
        return !IsWordOrHan(ch);
    }

    private static ParsedTask BuildParsed(string body, int bodyOffset, TokenHit hit)
    {
        var cutStart = hit.Range.Start;
        var cutEnd = hit.Range.End;
        var hasSpaceBefore = cutStart > 0 && body[cutStart - 1] == ' ';
        var hasSpaceAfter = cutEnd < body.Length && body[cutEnd] == ' ';

        string showRaw;
        if (hasSpaceBefore && hasSpaceAfter)
        {
            showRaw = body[..cutStart] + body[(cutEnd + 1)..];
        }
        else if (hasSpaceBefore && cutEnd < body.Length && !IsWordOrHan(body[cutEnd]))
        {
            cutStart--;
            showRaw = body[..cutStart] + body[cutEnd..];
        }
        else
        {
            showRaw = body[..cutStart] + body[cutEnd..];
        }
        return new ParsedTask(hit.Day, hit.At, showRaw.Trim(), new Span(bodyOffset + hit.Range.Start, bodyOffset + hit.Range.End));
    }

    public static string? Complete(string rawWord, Templates.Moment now)
    {
        var word = rawWord.Trim();
        if (word.Length == 0) return null;
        var (datePart, timeSuffix, invalidTime) = SplitTrailingTime(word);
        if (invalidTime || ResolveDateWord(datePart, now.Day) is not { } resolvedDay) return null;
        return timeSuffix is not null ? $"@{resolvedDay.Formatted} {timeSuffix}" : $"@{resolvedDay.Formatted}";
    }

    private static (string DateWord, string? Time, bool InvalidTime) SplitTrailingTime(string input)
    {
        var trimmed = input.Trim();
        var spaceIdx = trimmed.LastIndexOf(' ');
        if (spaceIdx > 0)
        {
            var cols = trimmed[(spaceIdx + 1)..].Split(':');
            if (cols.Length == 2 &&
                int.TryParse(cols[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) &&
                int.TryParse(cols[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m))
            {
                if (h is < 0 or > 23 || m is < 0 or > 59) return (trimmed, null, true);
                var head = trimmed[..spaceIdx].Trim();
                if (head.Length > 0)
                    return (head, string.Create(CultureInfo.InvariantCulture, $"{h:D2}:{m:D2}"), false);
            }
        }

        var match = ChineseTimeRegex().Match(trimmed);
        if (match.Success)
        {
            var head = match.Groups[1].Value.Trim();
            if (head.Length > 0 && int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var rawHour))
            {
                var period = match.Groups[2].Success ? match.Groups[2].Value : null;
                var isHalf = match.Groups[4].Success;
                var minute = isHalf ? 30 : (match.Groups[5].Success && int.TryParse(match.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var em) ? em : 0);
                if (minute is < 0 or > 59) return (trimmed, null, true);

                int hour;
                switch (period)
                {
                    case "下午" or "傍晚":
                        if (rawHour is >= 1 and <= 11) hour = rawHour + 12;
                        else if (rawHour == 12) hour = 12;
                        else return (trimmed, null, true);
                        break;
                    case "晚上":
                        if (rawHour is >= 1 and <= 11) hour = rawHour + 12;
                        else return (trimmed, null, true);
                        break;
                    case "中午":
                        if (rawHour == 12) hour = 12;
                        else if (rawHour is 1 or 2) hour = rawHour + 12;
                        else if (rawHour == 11) hour = 11;
                        else return (trimmed, null, true);
                        break;
                    case "凌晨" or "早上" or "上午":
                        if (rawHour is < 0 or > 12 || (period == "凌晨" && rawHour == 12)) return (trimmed, null, true);
                        hour = rawHour;
                        break;
                    case null:
                        if (rawHour is < 0 or > 23) return (trimmed, null, true);
                        hour = rawHour;
                        break;
                    default:
                        hour = rawHour;
                        break;
                }
                if (hour is < 0 or > 23) return (trimmed, null, true);
                return (head, string.Create(CultureInfo.InvariantCulture, $"{hour:D2}:{minute:D2}"), false);
            }
        }
        return (trimmed, null, false);
    }

    private static CalendarDay? ResolveDateWord(string word, CalendarDay today)
    {
        switch (word.ToLowerInvariant())
        {
            case "今天" or "today": return today;
            case "明天" or "tomorrow": return today.AddingDays(1);
            case "后天": return today.AddingDays(2);
            case "大后天": return today.AddingDays(3);
            case "昨天" or "yesterday": return today.AddingDays(-1);
            case "月底": return new CalendarDay(today.Year, today.Month, CalendarDay.DaysInMonth(today.Year, today.Month));
            case "mon" or "monday": return NextWeekday(1, 0, today);
            case "tue" or "tues" or "tuesday": return NextWeekday(2, 0, today);
            case "wed" or "wednesday": return NextWeekday(3, 0, today);
            case "thu" or "thur" or "thurs" or "thursday": return NextWeekday(4, 0, today);
            case "fri" or "friday": return NextWeekday(5, 0, today);
            case "sat" or "saturday": return NextWeekday(6, 0, today);
            case "sun" or "sunday": return NextWeekday(7, 0, today);
        }

        var rest = word.AsSpan();
        var nextCount = 0;
        while (rest.StartsWith("下".AsSpan(), StringComparison.Ordinal))
        {
            nextCount++;
            rest = rest[1..];
        }
        if (rest.StartsWith("星期".AsSpan(), StringComparison.Ordinal) && ParseChineseWeekday(rest[2..].ToString()) is { } wd1)
            return NextWeekday(wd1, nextCount, today);
        if (rest.StartsWith("周".AsSpan(), StringComparison.Ordinal) && ParseChineseWeekday(rest[1..].ToString()) is { } wd2)
            return NextWeekday(wd2, nextCount, today);

        if (word.EndsWith('后'))
        {
            var core = word[..^1];
            (string Unit, char Kind)[] units = [("个月", 'm'), ("星期", 'w'), ("天", 'd'), ("日", 'd'), ("周", 'w'), ("月", 'm')];
            foreach (var (unit, kind) in units)
            {
                if (core.EndsWith(unit, StringComparison.Ordinal) &&
                    ParseSmallNumber(core[..^unit.Length].Trim()) is >= 0 and var n)
                {
                    return kind switch
                    {
                        'd' => today.AddingDays(n),
                        'w' => today.AddingDays(n * 7),
                        'm' => today.AddingMonths(n),
                        _ => null,
                    };
                }
            }
        }

        var dashParts = word.Split('-');
        if (dashParts.Length == 3 && dashParts[0].Length == 4 &&
            int.TryParse(dashParts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var y) &&
            int.TryParse(dashParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) &&
            int.TryParse(dashParts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var d) &&
            CalendarDay.IsValid(y, m, d))
        {
            return new CalendarDay(y, m, d);
        }
        if (dashParts.Length == 2 &&
            int.TryParse(dashParts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var m2) &&
            int.TryParse(dashParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var d2))
        {
            return ResolveMonthDay(m2, d2, today);
        }

        var monthIdx = word.IndexOf('月');
        if (monthIdx > 0)
        {
            var mStr = word[..monthIdx];
            var dStr = word[(monthIdx + 1)..];
            if (dStr.EndsWith('日') || dStr.EndsWith('号')) dStr = dStr[..^1];
            if (int.TryParse(mStr, NumberStyles.None, CultureInfo.InvariantCulture, out var mm) &&
                int.TryParse(dStr, NumberStyles.None, CultureInfo.InvariantCulture, out var dd))
            {
                return ResolveMonthDay(mm, dd, today);
            }
        }
        return null;
    }

    private static CalendarDay NextWeekday(int target, int weeksAhead, CalendarDay today)
    {
        var current = today.IsoWeekday;
        var diff = weeksAhead == 0 ? (target - current + 7) % 7 : (target - current) + 7 * weeksAhead;
        return today.AddingDays(diff);
    }

    private static CalendarDay? ResolveMonthDay(int month, int day, CalendarDay today)
    {
        if (CalendarDay.IsValid(today.Year, month, day))
        {
            var thisYear = new CalendarDay(today.Year, month, day);
            if (thisYear >= today) return thisYear;
        }
        return CalendarDay.IsValid(today.Year + 1, month, day) ? new CalendarDay(today.Year + 1, month, day) : null;
    }

    private static int? ParseChineseWeekday(string s) => s switch
    {
        "一" => 1, "二" => 2, "三" => 3, "四" => 4, "五" => 5, "六" => 6, "日" or "天" => 7, _ => null,
    };

    private static int? ParseSmallNumber(string s)
    {
        if (int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return n;
        return s switch
        {
            "一" => 1, "二" or "两" => 2, "三" => 3, "四" => 4, "五" => 5,
            "六" => 6, "七" => 7, "八" => 8, "九" => 9, "十" => 10, "半" => null,
            _ => s.StartsWith('十') && s.Length == 2 && ParseSmallNumber(s[1..]) is { } tail ? 10 + tail : null,
        };
    }

    public static Bucket Group(CalendarDay? day, string? at, Templates.Moment now)
    {
        if (day is not { } d) return Bucket.None;
        if (d < now.Day) return Bucket.Over;
        if (d > now.Day) return Bucket.Later;
        if (at is not null)
        {
            var nowTime = string.Create(CultureInfo.InvariantCulture, $"{now.Hour:D2}:{now.Minute:D2}");
            if (string.CompareOrdinal(at, nowTime) < 0) return Bucket.Over;
        }
        return Bucket.Today;
    }

    public static string? SetDate(string taskText, CalendarDay? day, string? at = null)
    {
        var breakIdx = taskText.IndexOfAny(['\n', '\r']);
        if (breakIdx < 0) breakIdx = taskText.Length;
        var firstLine = taskText[..breakIdx];
        var rest = taskText[breakIdx..];
        var parsed = Parse(firstLine);

        if (day is not { } targetDay)
        {
            if (parsed.TokenRange is not { } range) return null;
            var start = range.Start;
            var end = range.End;
            var spaceBefore = start > 0 && firstLine[start - 1] == ' ';
            var spaceAfter = end < firstLine.Length && firstLine[end] == ' ';
            string updatedFirst;
            if (spaceBefore && spaceAfter) updatedFirst = firstLine[..start] + firstLine[(end + 1)..];
            else if (spaceBefore) updatedFirst = firstLine[..(start - 1)] + firstLine[end..];
            else updatedFirst = firstLine[..start] + firstLine[end..];
            return updatedFirst + rest;
        }

        var newToken = at is not null ? $"@{targetDay.Formatted} {at}" : $"@{targetDay.Formatted}";
        if (parsed.TokenRange is { } existing)
        {
            var updated = firstLine[..existing.Start] + newToken + firstLine[existing.End..] + rest;
            return updated == taskText ? null : updated;
        }

        var insertAt = firstLine.Length;
        while (insertAt > 0 && firstLine[insertAt - 1] == ' ') insertAt--;
        var needsLeadSpace = insertAt > 0 && firstLine[insertAt - 1] != ' ';
        var sb = new StringBuilder(firstLine.Length + newToken.Length + rest.Length + 1);
        sb.Append(firstLine, 0, insertAt);
        if (needsLeadSpace) sb.Append(' ');
        sb.Append(newToken);
        sb.Append(firstLine, insertAt, firstLine.Length - insertAt);
        sb.Append(rest);
        return sb.ToString();
    }

    private static int FindTaskBodyStart(string line)
    {
        var i = 0;
        while (i < line.Length && line[i] is ' ' or '\t' or '>') i++;
        if (i < line.Length && line[i] is '-' or '*' or '+')
        {
            var p = i + 1;
            while (p < line.Length && line[p] == ' ') p++;
            if (p + 2 < line.Length && line[p] == '[' && line[p + 2] == ']')
            {
                var after = p + 3;
                while (after < line.Length && line[after] == ' ') after++;
                return after;
            }
        }
        return 0;
    }

    private static List<Span> InlineCodeRanges(string line)
    {
        var ranges = new List<Span>();
        var i = 0;
        while (i < line.Length)
        {
            if (line[i] == '\\') { i += 2; continue; }
            if (line[i] == '`')
            {
                var ticks = 1;
                while (i + ticks < line.Length && line[i + ticks] == '`') ticks++;
                var close = i + ticks;
                var found = -1;
                while (close < line.Length)
                {
                    if (line[close] == '`')
                    {
                        var run = 1;
                        while (close + run < line.Length && line[close + run] == '`') run++;
                        if (run == ticks) { found = close + run; break; }
                        close += run;
                    }
                    else close++;
                }
                if (found >= 0) { ranges.Add(new Span(i, found)); i = found; continue; }
                i += ticks;
                continue;
            }
            i++;
        }
        return ranges;
    }

    private static bool IsWhitespaceChar(char ch) => ch is ' ' or '\t';

    private static bool IsWordOrHan(char ch)
    {
        var u = (int)ch;
        if (u is (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A) or 0x5F) return true;
        return u is (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF);
    }
}
