using Markio.Text;

namespace Markio;

/// <summary>结果里的一处怎么写：侧栏窄，前面太长就从命中的地方附近说起。</summary>
/// <param name="Marks">命中的字在哪里。</param>
/// <param name="Fresh">要换的时候，换上去的字在哪里，紧跟着旧的。</param>
public sealed record HitWords(string Text, Values<Span> Marks, Values<Span> Fresh)
{
    private const int Room = 20, Tight = 12, Most = 240;

    /// <param name="change">要换成什么，空的是只找不换。</param>
    public static HitWords Of(string line, IReadOnlyList<Span> marks, string? change)
    {
        var first = marks.Count > 0 ? marks[0].Start : 0;
        var from = 0;
        while (from < line.Length && line[from] is ' ' or '\t') from++;
        var start = Start(line, Math.Min(first, line.Length), from, change is null ? Room : Tight);
        var output = new System.Text.StringBuilder(start > from ? "…" : "");
        var (old, fresh, at) = (new List<Span>(), new List<Span>(), start);
        foreach (var mark in marks)
        {
            if (mark.Start < at || mark.End > line.Length) continue;
            output.Append(Flat(line[at..mark.Start]));
            old.Add(Put(line[mark.Start..mark.End]));
            if (change is not null) fresh.Add(Put(change));
            at = mark.End;
        }
        output.Append(Flat(line[at..Math.Min(line.Length, at + Most)]));
        return new HitWords(output.ToString(), [.. old], [.. fresh]);

        Span Put(string words)
        {
            var place = output.Length;
            output.Append(Flat(words));
            return new Span(place, output.Length);
        }
    }

    /// <summary>几行的写成一行，换行画成一个记号。</summary>
    private static string Flat(string words) => words.Replace("\r\n", "↵").Replace('\n', '↵').Replace('\r', '↵').Replace('\t', ' ');

    /// <summary>命中的前面最多留 <paramref name="room"/> 这么宽，汉字算两格。别从一个字的中间切开。</summary>
    private static int Start(string line, int first, int from, int room)
    {
        var at = first;
        while (at > from && room > 0)
        {
            at--;
            room -= line[at] < 0x2E80 ? 1 : 2;
        }
        return at > from && at < line.Length && char.IsLowSurrogate(line[at]) ? at + 1 : at;
    }
}
