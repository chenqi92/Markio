using System.Globalization;
using System.Text;

namespace Markio.Text;

/// <summary>
/// 换成小写、把重音合成一个字。比较文件名、标题、引用的名字都靠它，几个平台必须算出一样的结果，所以不用系统的。
/// </summary>
internal static class Fold
{
    /// <summary>逐字换成小写，不看前后：词尾的 Σ 也是 σ，同一个名字接着写别的字还认得出来。</summary>
    public static string Lower(string text)
    {
        var first = 0;
        while (first < text.Length && !MayBeUpper(text[first])) first++;
        if (first == text.Length) return text;
        var output = new StringBuilder(text, 0, first, text.Length + 4);
        for (var at = first; at < text.Length; at++)
        {
            var unit = text[at];
            if (unit < 128) output.Append(Ascii.Lower(unit));
            else if (!MayBeUpper(unit)) output.Append(unit);
            else if (unit == '\u0130') output.Append("i\u0307");
            else if (char.IsHighSurrogate(unit) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]))
            {
                var code = char.ConvertToUtf32(unit, text[++at]);
                output.Append(char.ConvertFromUtf32(Lowers.Of(code)));
            }
            else output.Append((char)Lowers.Of(unit));
        }
        return output.ToString();
    }

    /// <summary>一个码位的小写。变了以后不止一个的（<c>İ</c>）原样返回，前后的位置才对得上。</summary>
    public static int Small(int code) => Lowers.Of(code);

    /// <summary>重音写成一个字还是拆成两个，看起来一样，查表之前都换成合写的那一种。</summary>
    public static string Compose(string text)
    {
        var at = 0;
        while (at < text.Length && IsSettled(text[at])) at++;
        return at == text.Length ? text : Marks.Compose(text);
    }

    /// <summary>重音怎么写都算一样。</summary>
    public static bool Same(string? one, string? other)
    {
        if (string.Equals(one, other, StringComparison.Ordinal)) return true;
        return one is not null && other is not null && string.Equals(Compose(one), Compose(other), StringComparison.Ordinal);
    }

    /// <summary>按码位排。直接比 <see cref="string"/> 是按 UTF-16 排的，表情会排到别处去。</summary>
    public static int Order(string one, string other)
    {
        var (a, b) = (Compose(one), Compose(other));
        var same = a.AsSpan().CommonPrefixLength(b);
        if (same == a.Length || same == b.Length) return a.Length - b.Length;
        // 一对里的后半个不同，前半个一样，比后半个就行。
        var (x, y) = (a[same], b[same]);
        return char.IsSurrogate(x) == char.IsSurrogate(y) ? x - y : char.IsSurrogate(x) ? 1 : -1;
    }

    /// <summary>重音怎么写都算同一个键。</summary>
    public sealed class Comparer : IEqualityComparer<string>
    {
        public static readonly Comparer It = new();

        public bool Equals(string? one, string? other) => Same(one, other);

        public int GetHashCode(string text) => StringComparer.Ordinal.GetHashCode(Compose(text));
    }

    /// <summary>小写的 ASCII、汉字、假名、韩文这些没有大写，不用查表。</summary>
    private static bool MayBeUpper(char unit) => unit is >= 'A' and <= 'Z' or >= '\u00C0' and < '\u2E80' or >= '\uA640' and < '\uAC00' or >= '\uD800' and < '\uE000' or >= '\uFF21';

    /// <summary>自己就是合写好的，后面跟什么也不会变。常见的文字几乎都是。</summary>
    private static bool IsSettled(char unit) => unit is < '\u0300' or >= '\u2010' and <= '\u2027' or >= '\u3000' and <= '\u3029'
        or >= '\u3030' and <= '\u3098' or >= '\u309B' and <= '\u9FFF' or >= '\uFF00' and <= '\uFFEF';

    /// <summary>大写变小写。</summary>
    private static class Lowers
    {
        private static readonly List<(int From, int To, int Step, int Shift)> Runs = Read();

        public static int Of(int code)
        {
            var (low, high) = (0, Runs.Count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (Runs[middle].To < code) low = middle + 1; else high = middle;
            }
            if (low == Runs.Count) return code;
            var run = Runs[low];
            return run.From <= code && (code - run.From) % run.Step == 0 ? code + run.Shift : code;
        }

        private static List<(int, int, int, int)> Read()
        {
            var runs = new List<(int, int, int, int)>();
            foreach (var word in UnicodeData.Words(UnicodeData.Lowers))
            {
                // `41-5a+32`、`100~12e+1`、`178-121`：最后一个正负号后面是十进制的差。
                var sign = word.LastIndexOfAny(['+', '-']);
                var codes = word.AsSpan(0, sign);
                var dash = codes.IndexOfAny('-', '~');
                var from = CodeSet.Hex(dash < 0 ? codes : codes[..dash]);
                var to = dash < 0 ? from : CodeSet.Hex(codes[(dash + 1)..]);
                runs.Add((from, to, dash >= 0 && codes[dash] == '~' ? 2 : 1, int.Parse(word.AsSpan(sign), CultureInfo.InvariantCulture)));
            }
            return runs;
        }
    }

    /// <summary>规范合成（NFC）：先全拆开，附标按次序排好，再能合的都合起来。</summary>
    private static class Marks
    {
        private const int L = 0x1100, V = 0x1161, T = 0x11A7, S = 0xAC00;
        private const int Vowels = 21, Tails = 28, Syllables = 19 * Vowels * Tails;

        private static readonly Dictionary<int, int[]> Parts = [];
        private static readonly Dictionary<(int, int), int> Wholes = [];
        private static readonly Dictionary<int, int> Orders = [];

        static Marks()
        {
            Read(UnicodeData.Splits, (code, parts) => Parts[code] = parts);
            Read(UnicodeData.Pairs, (code, parts) =>
            {
                Parts[code] = parts;
                Wholes[(parts[0], parts[1])] = code;
            });
            foreach (var word in UnicodeData.Words(UnicodeData.Orders))
            {
                var sign = word.IndexOf('=');
                var dash = word.AsSpan(0, sign).IndexOf('-');
                var from = CodeSet.Hex(word.AsSpan(0, dash < 0 ? sign : dash));
                var to = CodeSet.Hex(word.AsSpan(dash + 1, sign - dash - 1));
                for (var code = from; code <= to; code++) Orders[code] = int.Parse(word.AsSpan(sign + 1), CultureInfo.InvariantCulture);
            }
        }

        private static void Read(string table, Action<int, int[]> found)
        {
            var next = 0;
            foreach (var word in UnicodeData.Words(table))
            {
                var colon = word.IndexOf(':');
                if (colon >= 0) next = CodeSet.Hex(word.AsSpan(0, colon));
                found(next++, [.. word[(colon + 1)..].Split('.').Select(part => CodeSet.Hex(part))]);
            }
        }

        public static string Compose(string text)
        {
            var codes = new List<int>(text.Length);
            for (var at = 0; at < text.Length; at++)
            {
                var isPair = char.IsHighSurrogate(text[at]) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]);
                Split(isPair ? char.ConvertToUtf32(text[at], text[++at]) : text[at], codes);
            }
            Arrange(codes);
            Join(codes);
            var output = new StringBuilder(codes.Count);
            foreach (var code in codes)
            {
                if (code < 0x10000) output.Append((char)code); else output.Append(char.ConvertFromUtf32(code));
            }
            return output.ToString();
        }

        private static void Split(int code, List<int> codes)
        {
            if (code is >= S and < S + Syllables)
            {
                var index = code - S;
                codes.Add(L + index / (Vowels * Tails));
                codes.Add(V + index % (Vowels * Tails) / Tails);
                if (index % Tails > 0) codes.Add(T + index % Tails);
            }
            else if (code >= 0xC0 && Parts.TryGetValue(code, out var parts))
            {
                foreach (var part in parts) Split(part, codes);
            }
            else codes.Add(code);
        }

        private static int Order(int code) => code < 0x300 ? 0 : Orders.GetValueOrDefault(code);

        /// <summary>连着的附标按次序排，次序一样的不动。</summary>
        private static void Arrange(List<int> codes)
        {
            for (var start = 0; start < codes.Count; start++)
            {
                var end = start;
                while (end < codes.Count && Order(codes[end]) > 0) end++;
                if (end - start > 1)
                {
                    var sorted = codes.GetRange(start, end - start).OrderBy(Order).ToList();
                    for (var at = start; at < end; at++) codes[at] = sorted[at - start];
                }
                start = end;
            }
        }

        private static void Join(List<int> codes)
        {
            var (count, starter, last) = (0, -1, 0);
            foreach (var code in codes.ToArray())
            {
                var order = Order(code);
                // 中间隔着次序不比它小的，就合不过去。
                var isBlocked = starter < 0 || count > starter + 1 && last >= order;
                if (!isBlocked && Whole(codes[starter], code) is { } whole)
                {
                    codes[starter] = whole;
                    continue;
                }
                if (order == 0) starter = count;
                codes[count++] = code;
                last = order;
            }
            codes.RemoveRange(count, codes.Count - count);
        }

        private static int? Whole(int first, int second)
        {
            if (first is >= L and < L + 19 && second is >= V and < V + Vowels) return S + ((first - L) * Vowels + second - V) * Tails;
            if (first is >= S and < S + Syllables && (first - S) % Tails == 0 && second is > T and < T + Tails) return first + second - T;
            return Wholes.TryGetValue((first, second), out var whole) ? whole : null;
        }
    }
}
