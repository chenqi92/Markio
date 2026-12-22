namespace Markio.Text;

/// <summary>Markdown 的记号都是 ASCII，这几样判断用得最多。用 <c>using static</c> 引进来写着短。</summary>
internal static class Ascii
{
    public static bool IsBlank(char c) => c is ' ' or '\t';

    public static bool IsNewline(char c) => c is '\n' or '\r';

    /// <summary>ASCII 的空白，含换行。</summary>
    public static bool IsSpace(char c) => c is ' ' or >= '\t' and <= '\r';

    public static bool IsDigit(char c) => char.IsAsciiDigit(c);

    public static char Lower(char c) => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;

    public static bool IsLetter(char c) => char.IsAsciiLetter(c);

    public static bool IsAlphanumeric(char c) => char.IsAsciiLetterOrDigit(c);

    /// <summary>能用反斜杠转义的标点。</summary>
    public static bool IsPunctuation(char c) => c is > ' ' and < '\x7f' && !char.IsAsciiLetterOrDigit(c);

    /// <summary>
    /// 读一个不带符号的数，读不成是空的。前面允许有一个加号，YAML 里 <c>\x+1</c> 这种写法别的端都认。
    /// </summary>
    public static uint? Number(ReadOnlySpan<char> digits, uint radix)
    {
        var isNegative = digits is ['-', ..];
        if (isNegative || digits is ['+', ..]) digits = digits[1..];
        if (digits.IsEmpty) return null;
        ulong value = 0;
        foreach (var digit in digits)
        {
            // 不是数字的找到的是 -1，变成无符号的就比什么进制都大。
            var one = (uint)"0123456789abcdef".IndexOf(Lower(digit));
            if (one >= radix) return null;
            value = value * radix + one;
            if (value > uint.MaxValue) return null;
        }
        return isNegative && value > 0 ? null : (uint)value;
    }
}
