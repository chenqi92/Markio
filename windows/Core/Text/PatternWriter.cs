using System.Globalization;
using System.Text;

namespace Markio.Text;

/// <summary>把人写的正则改写成 .NET 认的，顺便说清楚写错在哪里。</summary>
/// <remarks>
/// 几处不一样：占两个位置的字算一个字；换行有三种，写成 <c>\n</c> 的碰上 <c>\r\n</c> 也要认；几组从左往右编号，起了名字的也算；
/// 别的端认的 <c>\Q…\E</c>、<c>a++</c>、<c>\h</c>、<c>\R</c>、<c>\x{…}</c>、<c>\p{Han}</c> 换成同样意思的写法。
/// </remarks>
internal sealed class PatternWriter
{
    private const string Pair = @"[\uD800-\uDBFF][\uDC00-\uDFFF]", HanPair = @"[\uD840-\uD8BF][\uDC00-\uDFFF]";
    private const string Han = @"\u3005-\u3007\u3021-\u3029\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF";
    private const string Kana = @"\u3040-\u30FF\u3100-\u312F\u31A0-\u31BF\u31F0-\u31FF\uFF66-\uFF9F";
    private const string Wordy = @"[\p{L}\p{M}\p{N}_-[" + Han + Kana + "]]";

    /// <summary>两边不都是西文的字。</summary>
    public const string Edge = $"(?:(?<!{Wordy})|(?!{Wordy}))";

    private readonly string words;
    private readonly bool seesPairs, isLinear;
    private readonly StringBuilder output = new();
    private int at;

    /// <summary>刚写完的、能重复的那一样从 <see cref="output"/> 的哪里开始，没有是 -1。</summary>
    private int atom = -1;

    /// <summary>还没收尾的括号各从哪里开始，外面的点管不管换行。</summary>
    private readonly Stack<(int Start, bool IsDotAll)> opens = new();
    private bool isDotAll;
    private int groups;
    private readonly Dictionary<string, int> names = [];
    private readonly int allGroups;

    public PatternWriter(string words, bool seesPairs) : this(words, seesPairs, isLinear: false)
    {
        try
        {
            Linear = new PatternWriter(words, seesPairs, isLinear: true).Text;
        }
        catch (NotSupportedException)
        {
            // 有它不会的写法。
        }
    }

    private PatternWriter(string words, bool seesPairs, bool isLinear)
    {
        (this.words, this.seesPairs, this.isLinear) = (words, seesPairs, isLinear);
        allGroups = Enumerable.Range(0, words.Length).Count(place => IsCapture(place) && (place == 0 || words[place - 1] != '\\'));
        while (at < words.Length) Next();
        if (opens.Count > 0) throw new QueryException("有一个 ( 没有配上 )");
        Text = output.ToString();
    }

    public string Text { get; }

    /// <summary>给不回头的引擎的写法，它不会的是空的。</summary>
    public string? Linear { get; }

    /// <summary>写着 <c>^</c>。</summary>
    public bool HasStart { get; private set; }

    private char this[int place] => place < words.Length ? words[place] : '\0';

    private bool IsCapture(int place) => words[place] == '(' && (this[place + 1] != '?' || this[place + 2] == '<' && this[place + 3] is not ('=' or '!'));

    private void Put(string atom)
    {
        this.atom = output.Length;
        output.Append(atom);
    }

    private string AnyLetter => seesPairs ? $@"(?:[^\uD800-\uDFFF]|{Pair})" : @"[\s\S]";

    private const string Newline = @"(?:\r\n|\n)";

    private void Next()
    {
        switch (words[at])
        {
            case '\\': Escape(); break;
            case '[': Put(new SetReader(this).Read()); break;
            case '(': Open(); break;
            case ')': Close(); break;
            case '|':
                output.Append('|');
                (atom, at) = (-1, at + 1);
                break;
            case '*' or '+' or '?': Repeat(1); break;
            case '{' when Times() is > 0 and var length: Repeat(length); break;
            case '{': Put(@"\{"); at++; break;
            case '.':
                Put(isDotAll ? AnyLetter : seesPairs ? $@"(?:[^\n\r\uD800-\uDFFF]|{Pair})" : @"[^\n\r]");
                at++;
                break;
            case '^':
                // 以换行结尾的，后面那个空行没有开头。
                Put(isLinear ? "(?m:^)" : @"(?:\A|(?<=\n|\r(?!\n))(?!\z))");
                (HasStart, at) = (true, at + 1);
                break;
            case '$':
                Put(isLinear ? "(?m:$)" : @"(?:(?=\r|\z)|(?<!\r)(?=\n))");
                at++;
                break;
            case '\n': Put(Newline); at++; break;
            default:
                Put(Literal(ReadCode()));
                break;
        }
    }

    private int ReadCode()
    {
        var code = Graphemes.Code(words, at);
        at += Letter.Width(code);
        return code;
    }

    private static string Literal(int code) => code < 0x10000 ? Escaped((char)code) : $"(?:{Halves(code)})";

    private static string Escaped(char unit) => unit is > ' ' and < '\x7f' && !char.IsAsciiLetterOrDigit(unit) && unit != '_' ? $@"\{unit}" : unit is <= ' ' or '\x7f' ? Unit(unit) : unit.ToString();

    private static string Unit(int unit) => $@"\u{unit:X4}";

    private static string Halves(int code) => string.Concat(char.ConvertFromUtf32(code).Select(unit => Unit(unit)));

    private static NotSupportedException Beyond() => new();

    // 重复

    private static string Alone(char sign) => $@"{sign} 前面没有要重复的字，要找 {sign} 本身就写成 \{sign}";

    /// <summary><c>{1,3}</c> 有多长，不是这样写的是 0。</summary>
    private int Times()
    {
        var end = words.IndexOf('}', at);
        if (end < 0) return 0;
        var parts = words[(at + 1)..end].Split(',');
        if (parts.Length > 2 || parts[0].Length == 0 || parts.Any(part => !part.All(char.IsAsciiDigit))) return 0;
        if (parts is [var least, { Length: > 0 } most] && double.Parse(least, CultureInfo.InvariantCulture) > double.Parse(most, CultureInfo.InvariantCulture))
        {
            throw new QueryException($"{words[at..(end + 1)]} 里最少比最多还大");
        }
        return end + 1 - at;
    }

    private void Repeat(int length)
    {
        if (atom < 0) throw new QueryException(Alone(words[at]));
        output.Append(words, at, length);
        at += length;
        if (this[at] == '?')
        {
            output.Append('?');
            at++;
        }
        else if (this[at] == '+')
        {
            // 吃进去就不吐出来的。
            if (isLinear) throw Beyond();
            output.Insert(atom, "(?>").Append(')');
            at++;
        }
        // 已经重复过的不能再重复，由引擎去报。
    }

    // 括号

    private void Open()
    {
        var start = output.Length;
        if (IsCapture(at))
        {
            groups++;
            output.Append("(?<").Append(groups).Append('>');
            at++;
            if (this[at] == '?')
            {
                var end = words.IndexOf('>', at);
                if (end < 0) throw new QueryException("有一个 ( 没有配上 )");
                names[words[(at + 2)..end]] = groups;
                at = end + 1;
            }
        }
        else if (this[at + 1] != '?')
        {
            output.Append('(');
            at++;
        }
        else
        {
            // `(?:`、`(?<=`、`(?i)` 都到第一个收尾的记号为止。
            var end = at + 2;
            while (end < words.Length && !":=!>)".Contains(words[end])) end++;
            var head = words[at..Math.Min(end + 1, words.Length)];
            if (isLinear && head is not "(?:" && !head.StartsWith("(?i", StringComparison.Ordinal)) throw Beyond();
            var isFlags = head[^1] == ')';
            var flags = head.Trim('(', '?', ':', ')').Split('-');
            var wasDotAll = isDotAll;
            if (flags[0].Contains('s')) isDotAll = true;
            else if (flags.Length > 1 && flags[1].Contains('s')) isDotAll = false;
            output.Append(head);
            at = end + 1;
            if (isFlags)
            {
                atom = -1;
                return;
            }
            opens.Push((start, wasDotAll));
            atom = -1;
            return;
        }
        opens.Push((start, isDotAll));
        atom = -1;
    }

    private void Close()
    {
        if (!opens.TryPop(out var open)) throw new QueryException(@"有一个 ) 前面没有 (，要找括号本身就写成 \)");
        output.Append(')');
        (atom, isDotAll, at) = (open.Start, open.IsDotAll, at + 1);
    }

    // 反斜杠

    private void Escape()
    {
        var sign = this[at + 1];
        if (at + 1 == words.Length) throw new QueryException(@"末尾的 \ 后面还少一个字，要找 \ 本身就写成 \\");
        at += 2;
        switch (sign)
        {
            case 'n' or '\n': Put(Newline); break;
            case 'R': Put(@"(?:\r\n|[\n\v\f\r\x85\u2028\u2029])"); break;
            case 'h': Put(@"[\p{Zs}\t]"); break;
            case 'H': Put(Others(@"\p{Zs}\t")); break;
            case 'Q':
                while (at < words.Length && string.CompareOrdinal(words, at, @"\E", 0, 2) != 0) Put(this[at] == '\n' ? Read(Newline) : Literal(ReadCode()));
                at = Math.Min(at + 2, words.Length);
                break;
            case 'E': break;
            case 'Z':
                if (isLinear) throw Beyond();
                Put(@"(?:(?=\r?\n?\z)(?!(?<=\r)\n))");
                break;
            case 'w': Put(seesPairs ? $@"(?:\w|{HanPair})" : @"\w"); break;
            case 'W': Put(seesPairs ? $@"(?:(?![\uD800-\uDFFF])\W|(?!{HanPair}){Pair})" : @"\W"); break;
            case 'D' or 'S': Put(seesPairs ? $@"(?:(?![\uD800-\uDFFF])\{sign}|{Pair})" : $@"\{sign}"); break;
            case 'x' when this[at] == '{': Put(Literal(ReadHex())); break;
            case 'p' or 'P' when this[at] == '{':
                var (inside, isOut) = Property(sign == 'P');
                Put(isOut ? Others(inside) : inside == Han && seesPairs ? $"(?:[{inside}]|{HanPair})" : $"[{inside}]");
                break;
            case 'k' when this[at] == '<':
                var end = words.IndexOf('>', at);
                var name = end < 0 ? "" : words[(at + 1)..end];
                if (isLinear) throw Beyond();
                Put($@"\k<{(names.TryGetValue(name, out var known) ? known.ToString(CultureInfo.InvariantCulture) : name)}>");
                at = end < 0 ? words.Length : end + 1;
                break;
            case >= '1' and <= '9':
                if (isLinear) throw Beyond();
                var number = sign - '0';
                // 有那么多组才算两位，不然后一个是普通的数字。
                while (char.IsAsciiDigit(this[at]) && number * 10 + this[at] - '0' <= allGroups) number = number * 10 + this[at++] - '0';
                Put($"(?:\\{number})");
                break;
            default:
                if (char.IsSurrogate(sign))
                {
                    at--;
                    Put(Literal(ReadCode()));
                }
                else Put($@"\{sign}");
                break;
        }
    }

    /// <summary>不在这几样里的一个字。</summary>
    private string Others(string inside) => seesPairs ? $@"(?:[^{inside}\uD800-\uDFFF]|{Pair})" : $"[^{inside}]";

    private string Read(string what)
    {
        at++;
        return what;
    }

    /// <summary><c>{1F375}</c> 是哪个字。</summary>
    private int ReadHex()
    {
        var end = words.IndexOf('}', at);
        if (end < 0 || !int.TryParse(words.AsSpan(at + 1, end - at - 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) || code > 0x10FFFF || code is >= 0xD800 and < 0xE000)
        {
            throw new QueryException("这个正则写得不对");
        }
        at = end + 1;
        return code;
    }

    /// <summary><c>{L}</c>、<c>{Han}</c> 换成方括号里能写的，和是不是反过来的。</summary>
    private (string Inside, bool IsOut) Property(bool isOut)
    {
        var end = words.IndexOf('}', at);
        if (end < 0) throw new QueryException("这个正则写得不对");
        var name = words[(at + 1)..end];
        at = end + 1;
        if (name.StartsWith('^')) (name, isOut) = (name[1..], !isOut);
        var plain = name[(name.IndexOf('=') + 1)..].Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
        return (plain switch
        {
            "han" or "ishan" => Han,
            "hiragana" => @"\u3041-\u309F",
            "katakana" => @"\u30A0-\u30FF\u31F0-\u31FF\uFF66-\uFF9F",
            "alphabetic" or "alpha" or "letter" => @"\p{L}",
            "uppercase" or "upper" => @"\p{Lu}",
            "lowercase" or "lower" => @"\p{Ll}",
            "punctuation" or "punct" => @"\p{P}",
            "number" => @"\p{N}",
            "whitespace" or "space" => @"\s",
            _ => $@"\p{{{name}}}",
        }, isOut);
    }

    /// <summary>方括号里的一样一样。</summary>
    private sealed class SetReader(PatternWriter from)
    {
        private readonly StringBuilder inside = new();

        /// <summary>方括号里写不下的：占两个位置的字、套着的反过来的方括号。</summary>
        private readonly List<string> outside = [];

        /// <summary>占两个位置的字本来就在里面。</summary>
        private bool hasPairs;

        public string Read()
        {
            from.at++;
            var isOut = from[from.at] == '^';
            if (isOut) from.at++;
            // 紧跟着的 `]` 是一个字。
            for (var isFirst = true; ; isFirst = false)
            {
                if (from.at >= from.words.Length) throw new QueryException("有一个 [ 没有配上 ]");
                if (from[from.at] == ']' && !isFirst) break;
                Item(isOut);
            }
            from.at++;
            if (outside.Count == 0)
            {
                if (isOut) return hasPairs || !from.seesPairs ? $"[^{inside}{(from.seesPairs ? @"\uD800-\uDFFF" : "")}]" : $@"(?:[^{inside}\uD800-\uDFFF]|{Pair})";
                return hasPairs && from.seesPairs ? $@"(?:(?![\uD800-\uDFFF])[{inside}]|{Pair})" : $"[{inside}]";
            }
            var all = string.Join('|', inside.Length > 0 ? [$"[{inside}]", .. outside] : outside);
            if (!isOut) return $"(?:{all})";
            if (from.isLinear) throw Beyond();
            return $"(?:(?!{all}){from.AnyLetter})";
        }

        private void Item(bool isOut)
        {
            var sign = from[from.at];
            if (sign == '[')
            {
                if (from[from.at + 1] == ':')
                {
                    // `[:alpha:]` 和 `\p{alpha}` 一样。
                    var end = from.words.IndexOf(":]", from.at, StringComparison.Ordinal);
                    if (end < 0) throw new QueryException("有一个 [ 没有配上 ]");
                    var name = from.words[(from.at + 2)..end];
                    from.at = end + 2;
                    inside.Append(name switch { "digit" => @"\d", "alnum" => @"\p{L}\p{N}", "alpha" => @"\p{L}", "space" => @"\s", "punct" => @"\p{P}", "upper" => @"\p{Lu}", "lower" => @"\p{Ll}", _ => throw new QueryException("这个正则写得不对") });
                    return;
                }
                outside.Add(new SetReader(from).Read());
                return;
            }
            // 几个集合相减、相交，各家写法不一样，不猜。
            if (sign is '&' or '-' && from[from.at + 1] == sign) throw new QueryException("这个正则写得不对");
            if (sign == '\\' && Class(isOut)) return;
            if (sign == '\n')
            {
                from.at++;
                inside.Append(isOut ? @"\n\r" : @"\n");
                return;
            }
            var start = from.at;
            var first = Code();
            if (from[from.at] != '-' || from[from.at + 1] is ']' or '\0')
            {
                Put(first, first);
                return;
            }
            from.at++;
            if (from[from.at] == '\\' && "dDsSwWpPhH".Contains(from[from.at + 1]))
            {
                Put(first, first);
                Put('-', '-');
                return;
            }
            var last = Code();
            if (last < first) throw new QueryException($"{from.words[start..from.at]} 的前后反了");
            Put(first, last);
        }

        /// <summary><c>\d</c>、<c>\p{L}</c> 这样一下子好多字的。</summary>
        private bool Class(bool isOut)
        {
            var sign = from[from.at + 1];
            if (sign == '\0') throw new QueryException(@"末尾的 \ 后面还少一个字，要找 \ 本身就写成 \\");
            if (sign is 'd' or 's' or 'w' or 'D' or 'S' or 'W')
            {
                from.at += 2;
                inside.Append('\\').Append(sign);
                hasPairs = hasPairs || char.IsUpper(sign);
                if (sign == 'w' && from.seesPairs) outside.Add(HanPair);
                return true;
            }
            if (sign is 'h' or 'n' or '\n')
            {
                from.at += 2;
                // `[^\n]` 说的是不要换行，`\r` 也不要。
                inside.Append(sign == 'h' ? @"\p{Zs}\t" : isOut ? @"\n\r" : @"\n");
                return true;
            }
            if (sign is 'p' or 'P' && from[from.at + 2] == '{')
            {
                from.at += 2;
                var (what, isTurned) = from.Property(sign == 'P');
                if (isTurned) outside.Add(from.Others(what));
                else inside.Append(what);
                if (!isTurned && what == Han && from.seesPairs) outside.Add(HanPair);
                return true;
            }
            return false;
        }

        /// <summary>一个字，写成转义的也认。</summary>
        private int Code()
        {
            if (from[from.at] != '\\') return from.ReadCode();
            from.at++;
            var sign = from[from.at];
            switch (sign)
            {
                case 't' or 'r' or 'f' or 'v' or 'a' or 'e' or 'b':
                    from.at++;
                    return sign switch { 't' => 9, 'r' => 13, 'f' => 12, 'v' => 11, 'a' => 7, 'e' => 27, _ => 8 };
                case 'x' when from[from.at + 1] == '{':
                    from.at++;
                    return from.ReadHex();
                case 'x' or 'u':
                    var length = sign == 'x' ? 2 : 4;
                    if (from.at + 1 + length > from.words.Length || !int.TryParse(from.words.AsSpan(from.at + 1, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                    {
                        throw new QueryException("这个正则写得不对");
                    }
                    from.at += 1 + length;
                    return code;
                case >= 'a' and <= 'z' or >= 'A' and <= 'Z': throw new QueryException("这个正则写得不对");
                default: return from.ReadCode();
            }
        }

        private void Put(int first, int last)
        {
            if (first < 0x10000) inside.Append(first == last ? Escaped((char)first) : $"{Escaped((char)first)}-{Escaped((char)Math.Min(last, 0xFFFF))}");
            if (last < 0x10000) return;
            first = Math.Max(first, 0x10000);
            var (a, b) = (char.ConvertFromUtf32(first), char.ConvertFromUtf32(last));
            if (a[0] == b[0])
            {
                outside.Add($"{Unit(a[0])}[{Unit(a[1])}-{Unit(b[1])}]");
                return;
            }
            outside.Add($@"{Unit(a[0])}[{Unit(a[1])}-\uDFFF]");
            if (b[0] - a[0] > 1) outside.Add($@"[{Unit(a[0] + 1)}-{Unit(b[0] - 1)}][\uDC00-\uDFFF]");
            outside.Add($@"{Unit(b[0])}[\uDC00-{Unit(b[1])}]");
        }
    }
}
