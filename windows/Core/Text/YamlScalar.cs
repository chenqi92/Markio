using System.Globalization;
using System.Text;
using static Markio.Text.Ascii;

namespace Markio.Text;

internal enum YamlQuote : byte { None, Single, Double }

/// <summary>属性里一个值的读和写。写出来的必须能被别的 YAML 工具读懂，也必须能被自己读回同样的值。</summary>
internal static class YamlScalar
{
    /// <summary>引号里的内容，和引号后面的位置。没有在 <paramref name="end"/> 之前结束时是空的。</summary>
    public static (string Text, int End)? Unquote(Units text, int from, int end)
    {
        if (from >= end || text[from] is not ('\'' or '"')) return null;
        var quote = text[from];
        var output = new StringBuilder();
        for (var at = from + 1; at < end;)
        {
            var unit = text[at++];
            if (unit == quote)
            {
                if (quote == '"' || at >= end || text[at] != quote) return (output.ToString(), at);
                output.Append(quote);
                at++;
            }
            else if (unit == '\\' && quote == '"')
            {
                if (at >= end) return null;
                var escape = text[at++];
                var digits = escape switch { 'x' => 2, 'u' => 4, 'U' => 8, _ => 0 };
                if (digits == 0)
                {
                    output.Append(Simple(escape));
                    continue;
                }
                if (at + digits > end || Number(text.Slice(at, at + digits), 16) is not { } code || !Rune.IsValid(code)) return null;
                output.Append(char.ConvertFromUtf32((int)code));
                at += digits;
            }
            else output.Append(unit);
        }
        return null;
    }

    private static char Simple(char escape) => escape switch
    {
        'n' => '\n',
        't' => '\t',
        'r' => '\r',
        '0' => '\0',
        'e' => '\x1b',
        'a' => '\a',
        'b' => '\b',
        _ => escape,
    };

    /// <summary>不带引号的值是什么类型。</summary>
    /// <remarks>数字只认写回去还是同一串字的：<c>1.10</c>、<c>007</c>、<c>1e3</c> 都当文字，否则版本号和编号一显示就变样。</remarks>
    public static FrontValue Typed(string plain)
    {
        switch (plain)
        {
            case "true" or "True" or "TRUE": return new FrontValue.Bool(true);
            case "false" or "False" or "FALSE": return new FrontValue.Bool(false);
            case "~" or "null" or "Null" or "NULL": return new FrontValue.Raw(plain);
        }
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        var isNumeric = !plain.AsSpan().ContainsAnyExcept("0123456789-.");
        if (isNumeric && double.TryParse(plain, style, CultureInfo.InvariantCulture, out var number) && Numeral.Write(number) == plain) return new FrontValue.Number(number);
        return new FrontValue.Text(plain);
    }

    /// <summary>写一段文字。能照原来的引号写就照着写，写不了才换。<paramref name="inList"/> 是写在 <c>[…]</c> 里，多几个字要避开。</summary>
    public static string Write(string text, YamlQuote quote, bool inList)
    {
        if (quote == YamlQuote.None && IsPlainSafe(text, inList)) return text;
        if (quote == YamlQuote.Single && !text.Any(IsControl)) return "'" + Words.Replace(text, "'", "''") + "'";
        var output = new StringBuilder("\"");
        foreach (var unit in text)
        {
            switch (unit)
            {
                case '"': output.Append("\\\""); break;
                case '\\': output.Append(@"\\"); break;
                case '\n': output.Append(@"\n"); break;
                case '\r': output.Append(@"\r"); break;
                case '\t': output.Append(@"\t"); break;
                case var _ when IsRisky(unit): output.Append(CultureInfo.InvariantCulture, $"\\u{(int)unit:X4}"); break;
                default: output.Append(unit); break;
            }
        }
        return output.Append('"').ToString();
    }

    public static bool IsControl(char unit) => unit is < ' ' or >= '\x7f' and < '\xa0';

    /// <summary>控制字符，和有的工具当成换行的几个字。</summary>
    private static bool IsRisky(char unit) => IsControl(unit) || unit is '\uFEFF' or '\u2028' or '\u2029';

    /// <summary>不加引号会不会被读成别的东西。</summary>
    private static bool IsPlainSafe(string text, bool inList)
    {
        if (text.Length == 0 || Letter.IsWhite(text[0]) || Letter.IsWhite(text[^1]) || text[^1] == ':' || "-?:,[]{}#&*!|>'\"%@`=".Contains(text[0])) return false;
        for (var at = 0; at < text.Length; at++)
        {
            if (IsRisky(text[at]) || inList && text[at] is ',' or '[' or ']' or '{' or '}') return false;
            if (at > 0 && (text[at - 1] == ':' && text[at] == ' ' || IsBlank(text[at - 1]) && text[at] == '#')) return false;
        }
        // 看起来像布尔、空值、数字的文字要加引号，不然读回来就变类型了。
        return Typed(text) is FrontValue.Text && !Numeral.IsNumber(text) && Fold.Lower(text) is not ("yes" or "no" or "on" or "off" or "y" or "n");
    }
}
