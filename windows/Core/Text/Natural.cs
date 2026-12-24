using System.Globalization;

namespace Markio.Text;

/// <summary>名字的自然顺序：<c>第2节</c> 在 <c>第10节</c> 前面，不分大小写，汉字按拼音。</summary>
public static class Natural
{
    /// <summary>一个字一个字地比，头一个不一样的说了算；数字一整串当一个数。</summary>
    public static int Compare(string one, string other)
    {
        var (i, j) = (0, 0);
        while (i < one.Length && j < other.Length)
        {
            if (Ascii.IsDigit(one[i]) && Ascii.IsDigit(other[j]))
            {
                var a = Number(one, ref i);
                var b = Number(other, ref j);
                if (a.Length != b.Length) return a.Length - b.Length;
                if (a.SequenceCompareTo(b) is not 0 and var order) return order;
                continue;
            }
            if (one[i] != other[j] && LetterOrder.Compare(one[i], other[j]) is not 0 and var less) return less;
            (i, j) = (i + 1, j + 1);
        }
        if (i < one.Length || j < other.Length) return i < one.Length ? 1 : -1;
        // 只差大小写、前面补的零，也要有个定下来的先后。
        return string.CompareOrdinal(one, other);
    }

    /// <summary>一次排好许多个，和用 <see cref="Compare"/> 排出来的一样，上万个也快。</summary>
    public static List<T> Sorted<T>(IReadOnlyList<T> items, Func<T, string> name)
    {
        var names = items.Select(name).ToArray();
        var letters = new LetterOrder(names.Select(one => one.AsMemory()));
        var keys = Array.ConvertAll(names, one => Key(one, letters));
        var order = Enumerable.Range(0, names.Length).ToArray();
        Array.Sort(order, (a, b) =>
        {
            if (keys[a].AsSpan().SequenceCompareTo(keys[b]) is not 0 and var less) return less;
            return string.CompareOrdinal(names[a], names[b]) is not 0 and var exact ? exact : a - b;
        });
        return [.. order.Select(at => items[at])];
    }

    /// <summary>每个字换成它排在第几。一整串数字写成“数字、几位、每一位”，一个个比下去就是比大小。</summary>
    private static int[] Key(string name, LetterOrder letters)
    {
        var key = new List<int>(name.Length + 4);
        for (var at = 0; at < name.Length;)
        {
            if (!Ascii.IsDigit(name[at]))
            {
                key.Add(letters[name[at++]]);
                continue;
            }
            key.Add(letters['0']);
            var digits = Number(name, ref at);
            key.Add(digits.Length);
            foreach (var digit in digits) key.Add(digit);
        }
        return [.. key];
    }

    /// <summary>一整串数字，去掉前面补的零。位数多的就大，再长也不会算错。</summary>
    private static ReadOnlySpan<char> Number(string text, ref int at)
    {
        while (at < text.Length && text[at] == '0') at++;
        var start = at;
        while (at < text.Length && Ascii.IsDigit(text[at])) at++;
        return text.AsSpan(start, at - start);
    }
}

/// <summary>字和字之间的先后：标点、数字、字母，不分大小写；别的照系统的中文排序规则，汉字按拼音。</summary>
/// <remarks>先把用到的字排好，后面比的时候查表就行。</remarks>
internal sealed class LetterOrder
{
    /// <summary>出现过的每个字排在第几，一样先后的是同一个数。</summary>
    private readonly int[] ranks = new int[1 << 16];

    public int this[char unit] => ranks[unit];

    public LetterOrder(IEnumerable<ReadOnlyMemory<char>> texts)
    {
        var isUsed = new bool[1 << 16];
        isUsed['0'] = true;
        foreach (var text in texts) foreach (var unit in text.Span) isUsed[unit] = true;
        var used = Enumerable.Range(0, isUsed.Length).Where(unit => isUsed[unit]).Select(unit => (char)unit).ToArray();
        Array.Sort(used, Compare);
        for (var at = 0; at < used.Length; at++) ranks[used[at]] = at > 0 && Compare(used[at - 1], used[at]) == 0 ? ranks[used[at - 1]] : at + 1;
    }

    /// <summary>半角字符自己排，比问系统快得多。前面留着控制符和空格。</summary>
    private const string Listed = "_-,;:!?.'\"()[]{}@*/\\&#%`^+<=>|~$0123456789abcdefghijklmnopqrstuvwxyz";
    private const int First = 33;

    /// <summary>系统的排序规则里，只有中文的才按拼音。</summary>
    private static readonly CompareInfo Chinese = CultureInfo.GetCultureInfo("zh-Hans").CompareInfo;

    /// <param name="Place">半角字符是单数，别的字夹在两个半角字符中间，是双数。</param>
    /// <param name="Key">夹在同一处的，照系统给的这一串比。</param>
    private sealed record Weight(int Place, byte[] Key);

    /// <summary>见过的都记着。算两遍也是一样的，不用锁。</summary>
    private static readonly Weight?[] Weights = new Weight?[1 << 16];

    public static int Compare(char one, char other)
    {
        if (one == other) return 0;
        var (a, b) = (Weights[one] ??= Weigh(one), Weights[other] ??= Weigh(other));
        return a.Place != b.Place ? a.Place.CompareTo(b.Place) : a.Key.AsSpan().SequenceCompareTo(b.Key);
    }

    private static Weight Weigh(char unit)
    {
        if (unit < 128) return new Weight((Listed.IndexOf(Ascii.Lower(unit)) is >= 0 and var at ? at + First : unit) * 2 + 1, []);
        // 表情这些要两个位置的排在最后，按编号。
        if (char.IsSurrogate(unit)) return new Weight(int.MaxValue - 0xE000 + unit, []);
        var (text, low, high) = (unit.ToString(), 0, Listed.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Chinese.Compare(Listed[middle].ToString(), text, CompareOptions.IgnoreCase) < 0) low = middle + 1;
            else high = middle;
        }
        return new Weight((low + First) * 2, Chinese.GetSortKey(text, CompareOptions.IgnoreCase).KeyData);
    }
}
