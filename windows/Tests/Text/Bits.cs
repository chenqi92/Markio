using System.Text;
using Markio.Text;

namespace Markio.Tests.Text;

/// <summary>几处测试都要用的小东西。</summary>
internal static class Bits
{
    public static string Cut(this string text, Span range) => text[range.Start..range.End];

    public static string Repeat(this string text, int times) => new StringBuilder().Insert(0, text, times).ToString();

    /// <summary>照界面的做法，从后往前一处处改。</summary>
    public static string With(this string text, IEnumerable<TextEdit> edits) =>
        edits.Aggregate(text, (now, edit) => now[..edit.Range.Start] + edit.Text + now[edit.Range.End..]);

    /// <summary>出错时看得清楚的写法。</summary>
    public static string Show(this string? text)
    {
        if (text is null) return "空的";
        var output = new StringBuilder("“");
        foreach (var unit in text)
        {
            output.Append(unit switch
            {
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' or >= '\x7F' and < '\u00A0' or >= '\u0300' and < '\u0370' or >= '\u2000' and < '\u2010' => $"\\u{(int)unit:X4}",
                _ => unit.ToString(),
            });
        }
        return output.Append('”').ToString();
    }
}
