using System.Globalization;

namespace Markio.Text;

/// <summary>一堆码位，从小到大、两个一组地记着头尾。</summary>
internal sealed class CodeSet
{
    private readonly int[] ends;

    /// <param name="text">十六进制，空白隔开，<c>a-b</c> 是一段，两头都算。</param>
    public CodeSet(string text)
    {
        var parts = UnicodeData.Words(text);
        ends = new int[parts.Length * 2];
        for (var at = 0; at < parts.Length; at++)
        {
            var dash = parts[at].IndexOf('-');
            ends[at * 2] = Hex(dash < 0 ? parts[at] : parts[at].AsSpan(0, dash));
            ends[at * 2 + 1] = Hex(parts[at].AsSpan(dash + 1));
        }
    }

    public static int Hex(ReadOnlySpan<char> digits) => int.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    public bool Contains(int code)
    {
        // 找第一个不小于它的头或尾。正好是头尾，或者落在一段的尾上，就在里面。
        var at = Array.BinarySearch(ends, code);
        return at >= 0 || (~at & 1) == 1;
    }
}
