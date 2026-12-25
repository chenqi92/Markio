using System.Globalization;
using System.Text;

namespace Markio.Text;

/// <summary>
/// 按属性查：代码块写 <c>```查询</c>，排成表、清单或看板。
/// 规则和用例在 <c>dialect/view.json</c>。
/// </summary>
public static class PropQuery
{
    public enum LayoutKind
    {
        Table,
        List,
        Board,
    }

    public static string LabelOf(LayoutKind kind) => kind switch
    {
        LayoutKind.Table => "表",
        LayoutKind.List => "清单",
        LayoutKind.Board => "看板",
        _ => "表",
    };

    public sealed record DocEntry(string Path, IReadOnlyDictionary<string, FrontValue> Props);

    public sealed record BoardGroup(string Key, IReadOnlyList<string> Paths);

    public sealed record Evaluation(
        IReadOnlyList<string> Paths,
        LayoutKind Layout,
        IReadOnlyList<string> Columns,
        string? GroupBy,
        IReadOnlyList<BoardGroup> Groups,
        int? ErrorLine);

    public static Evaluation Run(string queryText, IReadOnlyList<DocEntry> docs, string today)
    {
        var todayYmd = CalendarDay.Parse(today) ?? new CalendarDay(2026, 1, 1);
        var layout = LayoutKind.Table;
        IReadOnlyList<string> columns = [];
        string? groupBy = null;
        (string Key, bool Desc)? sortSpec = null;
        int? limit = null;
        var filters = new List<Filter>();

        var rawLines = queryText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var idx = 0; idx < rawLines.Length; idx++)
        {
            var lineNo = idx + 1;
            var trimmed = rawLines[idx].Trim();
            if (trimmed.Length == 0) continue;

            foreach (var clause in SplitByConjunction(trimmed))
            {
                switch (ParseClause(clause, todayYmd))
                {
                    case Clause.Layout(var k, var by):
                        layout = k;
                        if (by is not null) groupBy = by;
                        break;
                    case Clause.Columns(var cols):
                        layout = LayoutKind.Table;
                        columns = cols;
                        break;
                    case Clause.Sort(var key, var desc):
                        sortSpec = (key, desc);
                        break;
                    case Clause.Limit(var n):
                        limit = n;
                        break;
                    case Clause.Where(var f):
                        filters.Add(f);
                        break;
                    default:
                        return new Evaluation([], LayoutKind.Table, [], null, [], lineNo);
                }
            }
        }

        var matched = docs.Where(doc => filters.All(f => EvaluateFilter(f, doc))).ToList();
        if (sortSpec is var (sortKey, sortDesc))
        {
            matched.Sort((a, b) =>
            {
                var (va, vb) = (LookupValue(sortKey, a), LookupValue(sortKey, b));
                if (va is null && vb is null) return CompareDefaultPath(a.Path, b.Path);
                if (va is null) return 1;
                if (vb is null) return -1;
                var cmp = CompareValues(va, vb);
                return cmp != 0 ? (sortDesc ? -cmp : cmp) : CompareDefaultPath(a.Path, b.Path);
            });
        }
        else
        {
            matched.Sort((a, b) => CompareDefaultPath(a.Path, b.Path));
        }

        if (limit is { } maxCount)
        {
            matched = [.. matched.Take(Math.Max(0, maxCount))];
        }

        var outPaths = matched.Select(d => d.Path).ToList();
        var groups = new List<BoardGroup>();
        if (layout == LayoutKind.Board && groupBy is not null)
        {
            var orderKeys = new List<string>();
            var buckets = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var emptyBucket = new List<string>();
            foreach (var doc in matched)
            {
                var values = StringValues(LookupValue(groupBy, doc));
                if (values.Count == 0) emptyBucket.Add(doc.Path);
                else
                {
                    foreach (var v in values)
                    {
                        if (!buckets.TryGetValue(v, out var list))
                        {
                            orderKeys.Add(v);
                            buckets[v] = list = [];
                        }
                        list.Add(doc.Path);
                    }
                }
            }
            foreach (var k in orderKeys) groups.Add(new BoardGroup(k, buckets[k]));
            if (emptyBucket.Count > 0) groups.Add(new BoardGroup("", emptyBucket));
        }

        return new Evaluation(outPaths, layout, columns, groupBy, groups, null);
    }

    private abstract record Clause
    {
        private Clause() { }
        public sealed record Layout(LayoutKind Kind, string? By) : Clause;
        public sealed record Columns(IReadOnlyList<string> Cols) : Clause;
        public sealed record Sort(string Key, bool Desc) : Clause;
        public sealed record Limit(int N) : Clause;
        public sealed record Where(Filter Value) : Clause;
        public sealed record Invalid : Clause;
    }

    private enum Op { Eq, Neq, Gt, Gte, Lt, Lte, Contains }

    private abstract record Filter
    {
        private Filter() { }
        public sealed record FromFolder(string Folder) : Filter;
        public sealed record Has(string Key) : Filter;
        public sealed record Missing(string Key) : Filter;
        public sealed record Compare(string Key, Op Op, string Rhs) : Filter;
    }

    private static List<string> SplitByConjunction(string line)
    {
        var parts = new List<string>();
        var inQuote = false;
        var start = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') { inQuote = !inQuote; continue; }
            if (!inQuote && line[i] == '且' && i > start && char.IsWhiteSpace(line[i - 1]) && i + 1 < line.Length && char.IsWhiteSpace(line[i + 1]))
            {
                var piece = line[start..i].Trim();
                if (piece.Length > 0) parts.Add(piece);
                start = i + 1;
            }
        }
        var tail = line[start..].Trim();
        if (tail.Length > 0) parts.Add(tail);
        return parts.Count == 0 ? [line] : parts;
    }

    private static string NormalizeOperatorsOutsideQuotes(string s)
    {
        var sb = new StringBuilder(s.Length);
        var inQuote = false;
        foreach (var ch in s)
        {
            if (ch == '"') { inQuote = !inQuote; sb.Append(ch); continue; }
            if (inQuote) { sb.Append(ch); continue; }
            sb.Append(ch switch
            {
                '＞' => '>',
                '＜' => '<',
                '＝' => '=',
                '！' => '!',
                _ => ch,
            });
        }
        return sb.ToString();
    }

    private static List<string>? Tokenize(string s)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            if (i >= s.Length) break;
            if (s[i] == '"')
            {
                i++;
                var start = i;
                while (i < s.Length && s[i] != '"') i++;
                if (i >= s.Length) return null;
                tokens.Add(s[start..i]);
                i++;
            }
            else if (OpStart(s, i) is { } op)
            {
                tokens.Add(op);
                i += op.Length;
            }
            else
            {
                var start = i;
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '"' && OpStart(s, i) is null) i++;
                tokens.Add(s[start..i]);
            }
        }
        return tokens;
    }

    private static string? OpStart(string s, int i)
    {
        if (i + 1 < s.Length && s.AsSpan(i, 2) is ">=" or "<=" or "!=") return s.Substring(i, 2);
        return s[i] is '=' or '>' or '<' ? s[i].ToString() : null;
    }

    private static Clause ParseClause(string raw, CalendarDay today)
    {
        if (Tokenize(NormalizeOperatorsOutsideQuotes(raw)) is not { Count: > 0 } tokens) return new Clause.Invalid();
        switch (tokens[0])
        {
            case "清单": return tokens.Count == 1 ? new Clause.Layout(LayoutKind.List, null) : new Clause.Invalid();
            case "表": return tokens.Count == 1 ? new Clause.Layout(LayoutKind.Table, null) : new Clause.Invalid();
            case "看板": return tokens.Count == 2 ? new Clause.Layout(LayoutKind.Board, tokens[1]) : new Clause.Invalid();
            case "列": return tokens.Count > 1 ? new Clause.Columns([.. tokens.Skip(1)]) : new Clause.Invalid();
            case "来自": return tokens.Count == 2 ? new Clause.Where(new Filter.FromFolder(tokens[1].Trim('/'))) : new Clause.Invalid();
            case "没有": return tokens.Count == 2 ? new Clause.Where(new Filter.Missing(tokens[1])) : new Clause.Invalid();
            case "排序":
                if (tokens.Count == 2) return new Clause.Sort(tokens[1], false);
                if (tokens.Count == 3 && (tokens[2] is "倒" or "降" || tokens[2].Equals("desc", StringComparison.OrdinalIgnoreCase)))
                    return new Clause.Sort(tokens[1], true);
                return new Clause.Invalid();
            case "最多":
                return tokens.Count == 2 && int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0
                    ? new Clause.Limit(n)
                    : new Clause.Invalid();
        }

        if (tokens.Count == 1)
        {
            return tokens[0] is "=" or "!=" or ">" or ">=" or "<" or "<=" or "包含"
                ? new Clause.Invalid()
                : new Clause.Where(new Filter.Has(tokens[0]));
        }
        if (tokens.Count != 3) return new Clause.Invalid();
        var (lhs, opToken, rhsRaw) = (tokens[0], tokens[1], tokens[2]);
        if (rhsRaw is "=" or "!=" or ">" or ">=" or "<" or "<=") return new Clause.Invalid();
        var op = opToken switch
        {
            "=" => (Op?)Op.Eq,
            "!=" => Op.Neq,
            ">" => Op.Gt,
            ">=" => Op.Gte,
            "<" => Op.Lt,
            "<=" => Op.Lte,
            "包含" => Op.Contains,
            _ => null,
        };
        return op is { } validOp
            ? new Clause.Where(new Filter.Compare(lhs, validOp, ResolveRelativeDate(rhsRaw, today)))
            : new Clause.Invalid();
    }

    private static string ResolveRelativeDate(string token, CalendarDay today)
    {
        if (token == "今天") return today.Formatted;
        if (token == "昨天") return today.AddingDays(-1).Formatted;
        if (token == "明天") return today.AddingDays(1).Formatted;
        if ((token.StartsWith("今天+", StringComparison.Ordinal) || token.StartsWith("今天-", StringComparison.Ordinal)) &&
            int.TryParse(token.AsSpan(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out var days))
        {
            return today.AddingDays((token[2] == '-' ? -1 : 1) * days).Formatted;
        }
        return token;
    }

    private static FrontValue? LookupValue(string key, DocEntry doc)
    {
        if (doc.Props.TryGetValue(key, out var direct)) return direct;
        if (key == "标签")
        {
            if (doc.Props.TryGetValue("tags", out var tags)) return tags;
            if (doc.Props.TryGetValue("tag", out var tag)) return tag;
        }
        foreach (var (k, v) in doc.Props)
        {
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase)) return v;
        }
        return null;
    }

    private static bool HasNonEmptyValue(FrontValue? value) => value switch
    {
        null => false,
        FrontValue.List(var items) => items.Count > 0,
        FrontValue.Text(var s) => s.Length > 0,
        FrontValue.Raw(var s) => s.Length > 0,
        FrontValue.Bool or FrontValue.Number => true,
        _ => false,
    };

    private static bool EvaluateFilter(Filter filter, DocEntry doc) => filter switch
    {
        Filter.FromFolder(var folder) => folder.Length == 0 || doc.Path == folder || doc.Path.StartsWith(folder + "/", StringComparison.Ordinal),
        Filter.Has(var key) => HasNonEmptyValue(LookupValue(key, doc)),
        Filter.Missing(var key) => !HasNonEmptyValue(LookupValue(key, doc)),
        Filter.Compare(var key, var op, var rhs) => EvaluateCompare(LookupValue(key, doc), op, rhs),
        _ => false,
    };

    private static bool EvaluateCompare(FrontValue? val, Op op, string rhs) => op switch
    {
        Op.Eq => val is not null && MatchesEqual(val, rhs),
        Op.Neq => val is null || !MatchesEqual(val, rhs),
        Op.Contains => val is not null && StringValues(val).Any(s => s.Contains(rhs, StringComparison.OrdinalIgnoreCase)),
        Op.Gt => val is not null && CompareScalarToRhs(val, rhs) > 0,
        Op.Gte => val is not null && CompareScalarToRhs(val, rhs) >= 0,
        Op.Lt => val is not null && CompareScalarToRhs(val, rhs) < 0,
        Op.Lte => val is not null && CompareScalarToRhs(val, rhs) <= 0,
        _ => false,
    };

    private static bool MatchesEqual(FrontValue val, string rhs) => val switch
    {
        FrontValue.Bool(var b) => ParseBool(rhs) == b,
        FrontValue.Number(var n) => double.TryParse(rhs, NumberStyles.Float, CultureInfo.InvariantCulture, out var rn) ? Math.Abs(n - rn) < 1e-9 : FormatNumber(n) == rhs,
        FrontValue.Text(var s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var ln) && double.TryParse(rhs, NumberStyles.Float, CultureInfo.InvariantCulture, out var rn) ? Math.Abs(ln - rn) < 1e-9 : s == rhs,
        FrontValue.Raw(var s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var ln) && double.TryParse(rhs, NumberStyles.Float, CultureInfo.InvariantCulture, out var rn) ? Math.Abs(ln - rn) < 1e-9 : s == rhs,
        FrontValue.List(var items) => items.Any(it => it == rhs),
        _ => false,
    };

    private static int? CompareScalarToRhs(FrontValue val, string rhs) => val switch
    {
        FrontValue.Number(var n) => double.TryParse(rhs, NumberStyles.Float, CultureInfo.InvariantCulture, out var rn) ? n.CompareTo(rn) : null,
        FrontValue.Text(var s) => CompareTextScalar(s, rhs),
        FrontValue.Raw(var s) => CompareTextScalar(s, rhs),
        _ => null,
    };

    private static int CompareTextScalar(string s, string rhs)
    {
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var ln) &&
            double.TryParse(rhs, NumberStyles.Float, CultureInfo.InvariantCulture, out var rn))
        {
            return ln.CompareTo(rn);
        }
        if (CalendarDay.Parse(s) is { } ld && CalendarDay.Parse(rhs) is { } rd) return ld.CompareTo(rd);
        return string.CompareOrdinal(s, rhs);
    }

    private static int CompareValues(FrontValue a, FrontValue b)
    {
        if (a is FrontValue.Number(var x) && b is FrontValue.Number(var y)) return x.CompareTo(y);
        if (a is FrontValue.Bool(var bx) && b is FrontValue.Bool(var by)) return bx.CompareTo(by);
        var sa = StringValues(a).FirstOrDefault() ?? "";
        var sb = StringValues(b).FirstOrDefault() ?? "";
        if (double.TryParse(sa, NumberStyles.Float, CultureInfo.InvariantCulture, out var nx) &&
            double.TryParse(sb, NumberStyles.Float, CultureInfo.InvariantCulture, out var ny))
        {
            return nx.CompareTo(ny);
        }
        if (CalendarDay.Parse(sa) is { } dx && CalendarDay.Parse(sb) is { } dy) return dx.CompareTo(dy);
        return Natural.Compare(sa, sb);
    }

    private static IReadOnlyList<string> StringValues(FrontValue? value) => value switch
    {
        null => [],
        FrontValue.Bool(var b) => [b ? "是" : "否"],
        FrontValue.Number(var n) => [FormatNumber(n)],
        FrontValue.Text(var s) => s.Length == 0 ? [] : [s],
        FrontValue.Raw(var s) => s.Length == 0 ? [] : [s],
        FrontValue.List(var items) => items,
        _ => [],
    };

    private static string FormatNumber(double n)
    {
        var rounded = Math.Round(n);
        return Math.Abs(n - rounded) < 1e-9 && Math.Abs(rounded) < long.MaxValue
            ? ((long)rounded).ToString(CultureInfo.InvariantCulture)
            : n.ToString(CultureInfo.InvariantCulture);
    }

    private static bool? ParseBool(string s) => s.ToLowerInvariant() switch
    {
        "是" or "true" or "真" or "yes" => true,
        "否" or "false" or "假" or "no" => false,
        _ => null,
    };

    private static int CompareDefaultPath(string a, string b)
    {
        var byStem = Natural.Compare(StemOf(a), StemOf(b));
        return byStem != 0 ? byStem : Natural.Compare(a, b);
    }

    private static string StemOf(string path)
    {
        var slash = path.LastIndexOf('/');
        var file = slash >= 0 ? path[(slash + 1)..] : path;
        var dot = file.LastIndexOf('.');
        return dot > 0 ? file[..dot] : file;
    }
}

/// <summary>纯整数日历日期（不依赖系统时区）。</summary>
public readonly record struct CalendarDay(int Year, int Month, int Day) : IComparable<CalendarDay>
{
    public int CompareTo(CalendarDay other)
    {
        if (Year != other.Year) return Year.CompareTo(other.Year);
        if (Month != other.Month) return Month.CompareTo(other.Month);
        return Day.CompareTo(other.Day);
    }

    public static bool operator <(CalendarDay left, CalendarDay right) => left.CompareTo(right) < 0;
    public static bool operator >(CalendarDay left, CalendarDay right) => left.CompareTo(right) > 0;
    public static bool operator <=(CalendarDay left, CalendarDay right) => left.CompareTo(right) <= 0;
    public static bool operator >=(CalendarDay left, CalendarDay right) => left.CompareTo(right) >= 0;

    public string Formatted => string.Create(CultureInfo.InvariantCulture, $"{Year:D4}-{Month:D2}-{Day:D2}");

    public static bool IsValid(int year, int month, int day) =>
        year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DaysInMonth(year, month);

    public static int DaysInMonth(int year, int month) => month switch
    {
        1 or 3 or 5 or 7 or 8 or 10 or 12 => 31,
        4 or 6 or 9 or 11 => 30,
        2 => IsLeapYear(year) ? 29 : 28,
        _ => 0,
    };

    public static bool IsLeapYear(int y) => (y % 4 == 0 && y % 100 != 0) || (y % 400 == 0);

    public static CalendarDay? Parse(string text)
    {
        var parts = text.Trim().Split('-');
        if (parts.Length != 3 || parts[0].Length != 4) return null;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var y) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var d) ||
            !IsValid(y, m, d))
        {
            return null;
        }
        return new CalendarDay(y, m, d);
    }

    public int EpochDays
    {
        get
        {
            var y = Year - (Month <= 2 ? 1 : 0);
            var era = (y >= 0 ? y : y - 399) / 400;
            var yoe = y - era * 400;
            var doy = (153 * (Month + (Month > 2 ? -3 : 9)) + 2) / 5 + Day - 1;
            var doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
            return era * 146097 + doe - 719468;
        }
    }

    public static CalendarDay FromEpochDays(int z)
    {
        var shifted = z + 719468;
        var era = (shifted >= 0 ? shifted : shifted - 146096) / 146097;
        var doe = shifted - era * 146097;
        var yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        var y = yoe + era * 400;
        var doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        var mp = (5 * doy + 2) / 153;
        var d = doy - (153 * mp + 2) / 5 + 1;
        var m = mp + (mp < 10 ? 3 : -9);
        return new CalendarDay(y + (m <= 2 ? 1 : 0), m, d);
    }

    public CalendarDay AddingDays(int delta) => FromEpochDays(EpochDays + delta);

    public CalendarDay AddingMonths(int delta)
    {
        var total = Year * 12 + (Month - 1) + delta;
        var newYear = total / 12;
        var newMonth = total % 12;
        if (newMonth < 0) { newMonth += 12; newYear--; }
        newMonth++;
        return new CalendarDay(newYear, newMonth, Math.Min(Day, DaysInMonth(newYear, newMonth)));
    }

    /// <summary>ISO 星期几：星期一 = 1 … 星期日 = 7。</summary>
    public int IsoWeekday
    {
        get
        {
            var mod = (EpochDays + 3) % 7;
            return (mod < 0 ? mod + 7 : mod) + 1;
        }
    }

    public (int WeekYear, int Week) IsoWeek
    {
        get
        {
            var thursday = AddingDays(4 - IsoWeekday);
            var jan1 = new CalendarDay(thursday.Year, 1, 1);
            return (thursday.Year, (thursday.EpochDays - jan1.EpochDays) / 7 + 1);
        }
    }
}
