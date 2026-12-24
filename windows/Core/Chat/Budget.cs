using Markio.Text;

namespace Markio.Chat;

/// <summary>装得下多少。估的，一个汉字算一个，四个西文字母算一个。</summary>
public static class Budget
{
    /// <summary>没说上下文多长的，按这么多。</summary>
    public const int Usual = 60_000;

    /// <summary>说了多长的，用它的七成，剩下的留给回答。</summary>
    public static int Room(int? context) => context is { } most ? (int)(most * 0.7) : Usual;

    public static int Size(ReadOnlySpan<char> text)
    {
        var (whole, quarter) = (0, 0);
        foreach (var one in text)
        {
            // 生僻字一个占两半，只算一次。
            if (char.IsLowSurrogate(one)) continue;
            if (one >= 0x2E80) whole++;
            else quarter++;
        }
        return whole + (quarter + 3) / 4;
    }

    public static int Size(Cleaned text) => Size(text.Text);

    /// <summary>从头放到放得下为止。</summary>
    /// <returns><c>Left</c> 是没给它看的字数，界面上要照实说。</returns>
    public static (Cleaned Kept, int Left) Fit(Cleaned text, int room)
    {
        if (Size(text) <= room) return (text, 0);
        var (at, quarters, all) = (0, 0L, Math.Max(0, room) * 4L);
        for (; at < text.Text.Length; at++)
        {
            var one = text.Text[at];
            if (!char.IsLowSurrogate(one)) quarters += one >= 0x2E80 ? 4 : 1;
            if (quarters > all) break;
        }
        // 断在一行的末尾，差得太多才从中间断。
        var line = at > 0 ? text.Text.LastIndexOf('\n', at - 1) + 1 : 0;
        if (line > at - at / 10) at = line;
        var kept = text.Head(at);
        return (kept, Count(text.Text.AsSpan(kept.Text.Length)));
    }

    /// <summary>从尾上往前放到放得下为止，是从哪里起。从一行的开头起，差得太多才从中间起。</summary>
    public static int Tail(string text, int room)
    {
        var (from, quarters, all) = (text.Length, 0L, Math.Max(0, room) * 4L);
        for (; from > 0; from--)
        {
            var one = text[from - 1];
            if (!char.IsLowSurrogate(one)) quarters += one >= 0x2E80 ? 4 : 1;
            if (quarters > all) break;
        }
        return from > 0 && text.IndexOf('\n', from - 1) is >= 0 and var end && end + 1 - from < (text.Length - from) / 10 ? end + 1 : from;
    }

    /// <summary>有多少字，和底下那一条数的一样：空白不算。</summary>
    public static int Count(ReadOnlySpan<char> text)
    {
        var count = 0;
        foreach (var one in text) if (!char.IsWhiteSpace(one) && !char.IsLowSurrogate(one)) count++;
        return count;
    }
}
