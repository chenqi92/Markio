namespace Markio.Text;

/// <summary>一个字变成小写是哪个字。变了以后不止一个字的当作没有小写，前后的位置才对得上。</summary>
internal static class LetterCase
{
    private static readonly char[] Small = Read();

    public static char Lower(char unit) => Small[unit];

    public static string Lower(string text) => string.Create(text.Length, text, (output, text) =>
    {
        for (var at = 0; at < output.Length; at++) output[at] = Small[text[at]];
    });

    /// <summary>还有哪几个字变成小写也是它，连它自己。一眼跳到下一处用。</summary>
    public static string Twins(char small) => string.Concat(Enumerable.Range(0, Small.Length).Where(unit => Small[unit] == small).Select(unit => (char)unit));

    private static char[] Read()
    {
        var small = new char[1 << 16];
        for (var unit = 0; unit < small.Length; unit++)
        {
            // 汉字和韩文没有大小写，不用一个个查。
            var isPlain = unit is >= 0x3000 and <= 0xA000 or >= 0xAC00 and <= 0xF000;
            small[unit] = (char)(isPlain ? unit : Fold.Small(unit));
        }
        return small;
    }
}
