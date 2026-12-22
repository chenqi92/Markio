using System.Globalization;
using System.Text.RegularExpressions;

namespace Markio.Text;

/// <summary>属性里的数字怎么写，和什么样的文字会被当成数字。</summary>
internal static partial class Numeral
{
    /// <summary>不用科学记数法，用最短的、读回来还是同一个数的写法。写不了的返回空的。</summary>
    public static string? Write(double number)
    {
        if (!double.IsFinite(number)) return null;
        if (number == Math.Truncate(number) && number is >= long.MinValue and < -(double)long.MinValue) return ((long)number).ToString(CultureInfo.InvariantCulture);
        var text = number.ToString("R", CultureInfo.InvariantCulture);
        var sign = text.IndexOf('E');
        if (sign < 0) return text;
        // `-1.25E-07`：先把小数点挪到数字最后面，再补上零。
        var minus = text[0] == '-' ? "-" : "";
        var digits = text[minus.Length..sign];
        var dot = digits.IndexOf('.');
        var power = int.Parse(text.AsSpan(sign + 1), CultureInfo.InvariantCulture) - (dot < 0 ? 0 : digits.Length - dot - 1);
        digits = digits.Replace(".", "");
        // 再大再小别的端就写不出来了。
        if (power is > 127 or < -128) return null;
        if (power >= 0) return minus + digits + new string('0', power);
        digits = digits.PadLeft(1 - power, '0');
        return $"{minus}{digits[..^-power]}.{digits[^-power..]}";
    }

    /// <summary>会不会被哪个工具读成数字，十六进制、无穷大这些也算。大写的 <c>0X</c> 不算，别的端也不算。</summary>
    public static bool IsNumber(string text) => Pattern().IsMatch(text);

    [GeneratedRegex(
        @"^[+-]?(?:[0-9]+\.?[0-9]*(?:e[+-]?[0-9]+)?|\.[0-9]+(?:e[+-]?[0-9]+)?|0(?-i:x)(?:[0-9a-f]+\.?[0-9a-f]*|\.[0-9a-f]+)(?:p[+-]?[0-9]+)?|inf(?:inity)?|s?nan(?:\((?:0(?-i:x)[0-9a-f]+|0[0-7]*|[1-9][0-9]*)?\))?)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
