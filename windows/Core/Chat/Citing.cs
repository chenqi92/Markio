using System.Text;

namespace Markio.Chat;

/// <summary>回答里的 <c>[3]</c>：编号对得上的变成能点的，对不上的去掉。代码里的不动。</summary>
public static class Citing
{
    /// <summary>点了跳到第几段，写在链接的地址里。</summary>
    public const string Scheme = "markio-cite:";

    /// <summary>那一段现在在哪里：开头还是那几个字的，有好几处就要离原来最近的。改没了的是空的。</summary>
    internal static Markio.Text.Span? Find(Cite cite, string text)
    {
        if (cite.Opening.Length == 0) return null;
        var (pieces, best) = (Reading.Pieces(text), (Markio.Text.Span?)null);
        for (var at = 0; at < pieces.Count; at++)
        {
            var start = pieces[at].Range.Start;
            if (best is { } known && Math.Abs(known.Start - cite.Start) <= Math.Abs(start - cite.Start)) continue;
            if (Last(at) is not (>= 0 and var last)) continue;
            // 原来有多长，亮起来的也差不多长。
            while (last + 1 < pieces.Count && pieces[last + 1].Section == pieces[at].Section && pieces[last + 1].Range.End - start <= cite.End - cite.Start) last++;
            best = new Markio.Text.Span(start, pieces[last].Range.End);
        }
        // 一处密钥跨着好几块的，一块块对不上，照原来的位置整段再对一次。
        if (best?.Start != cite.Start && cite.Start < cite.End && cite.End <= text.Length && Reading.Washed(text, new(cite.Start, cite.End))?.StartsWith(cite.Opening, StringComparison.Ordinal) == true) return new(cite.Start, cite.End);
        return best;

        // 从这一块起一块一块对，对到哪一块为止。
        int Last(int at)
        {
            var left = cite.Opening.AsSpan();
            for (var next = at; next < pieces.Count && pieces[next].Section == pieces[at].Section; next++)
            {
                // 夹在一段中间的图表，段落里没有它的字。
                if (next > at && pieces[next].IsLone) continue;
                var own = pieces[next].Text;
                if (left[0] != own[0] && left[0] != Cleaned.Key[0]) return -1;
                own = Cleaned.Of(own).Text;
                if (left.Length <= own.Length) return own.AsSpan().StartsWith(left) ? next : -1;
                if (!left.StartsWith(own) || left[own.Length] != '\n') return -1;
                left = left[(own.Length + 1)..];
                if (left.IsEmpty) return next;
                if (pieces[at].IsLone) return -1;
            }
            return -1;
        }
    }

    /// <summary>屏幕上摆的样子。</summary>
    /// <param name="isGrowing">还在往外说：末尾半个编号先不给看，不然会闪一下。</param>
    public static string Shown(string text, IReadOnlyCollection<int> known, bool isGrowing = false) => Turned(text, known, number => $"[\\[{number}\\]]({Scheme}{number})", isGrowing);

    /// <summary>拷贝出去、放进笔记的样子：编号换成指到那一篇的链接。</summary>
    /// <param name="link">第几段是哪一篇，写成什么。</param>
    public static string Plain(string text, IReadOnlyCollection<int> known, Func<int, string> link) => Turned(text, known, link, false);

    /// <summary>从屏幕上选的一段：摆成链接的编号换掉。</summary>
    public static string Back(string shown, Func<int, string> link)
    {
        var (output, from) = (new StringBuilder(shown.Length), 0);
        while (shown.IndexOf("[\\[", from, StringComparison.Ordinal) is >= 0 and var at)
        {
            var (middle, end) = (shown.IndexOf($"\\]]({Scheme}", at, StringComparison.Ordinal), shown.IndexOf(')', at));
            if (middle < 0 || end < middle || !int.TryParse(shown.AsSpan(at + 3, middle - at - 3), out var number))
            {
                output.Append(shown, from, at + 1 - from);
                from = at + 1;
                continue;
            }
            output.Append(shown, from, at - from).Append(link(number));
            from = end + 1;
        }
        return output.Append(shown, from, shown.Length - from).ToString();
    }

    private static string Turned(string text, IReadOnlyCollection<int> known, Func<int, string> write, bool isGrowing)
    {
        if (!text.Contains('[')) return text;
        var (output, at, ticks, fence) = (new StringBuilder(text.Length + 32), 0, 0, '\0');
        while (at < text.Length)
        {
            var one = text[at];
            if (one is '`' or '~')
            {
                var run = Run(text, at);
                if (ticks == 0 && run >= 3 && IsHead(text, at) && (fence == '\0' || fence == one)) fence = fence == '\0' ? one : '\0';
                else if (fence == '\0' && one == '`') ticks = ticks == 0 ? run : ticks == run ? 0 : ticks;
                output.Append(text, at, run);
                at += run;
                continue;
            }
            // 行内代码不会隔着空行。
            if (one == '\n' && at + 1 < text.Length && text[at + 1] == '\n') ticks = 0;
            if (one == '[' && fence == '\0' && ticks == 0 && Numbers(text, at) is var (numbers, end))
            {
                if (end < 0)
                {
                    // 说到一半，后面可能还有字。
                    if (isGrowing) return output.ToString().TrimEnd(' ');
                }
                // 后面跟着括号的是平常的链接，跟着冒号的是给链接写地址；挨着的 [1][2] 都是编号。
                else if (end >= text.Length || text[end] is not ('(' or ':') && (text[end] != '[' || Numbers(text, end) is not null))
                {
                    var good = numbers.Where(known.Contains).ToList();
                    // 去掉的前面不留空格。
                    if (good.Count == 0) while (output.Length > 0 && output[^1] == ' ') output.Length--;
                    foreach (var number in good) output.Append(write(number));
                    at = end;
                    continue;
                }
            }
            output.Append(one);
            at++;
        }
        return output.ToString();

        // 前面只有空白，是一行的开头。
        static bool IsHead(string text, int at) => at == 0 || text.AsSpan(0, at) is var before && before[(before.LastIndexOf('\n') + 1)..].IsWhiteSpace();

        static int Run(string text, int at)
        {
            var end = at;
            while (end < text.Length && text[end] == text[at]) end++;
            return end - at;
        }
    }

    /// <summary>从 <c>[</c> 起是不是一串编号：<c>[3]</c>、<c>[1, 4]</c>、<c>[1、4]</c>。没写完的 <c>End</c> 是 -1，不是的整个是空的。</summary>
    private static (List<int> Numbers, int End)? Numbers(string text, int at)
    {
        var (numbers, number, digits) = (new List<int>(), 0, 0);
        for (var next = at + 1; next < text.Length; next++)
        {
            var one = text[next];
            if (char.IsAsciiDigit(one))
            {
                if (++digits > 4) return null;
                number = number * 10 + (one - '0');
                continue;
            }
            if (one == ']')
            {
                if (digits == 0) return null;
                numbers.Add(number);
                return (numbers, next + 1);
            }
            if (one is not (',' or '，' or '、' or ' ') || numbers.Count == 0 && digits == 0) return null;
            if (digits > 0) numbers.Add(number);
            (number, digits) = (0, 0);
        }
        return (numbers, -1);
    }
}
