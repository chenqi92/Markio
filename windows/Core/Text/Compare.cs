namespace Markio.Text;

/// <summary>两份放在一起给人看，哪里不一样。</summary>
public static class Compare
{
    /// <summary><paramref name="now"/> 里要标出来的几段。改动小的只标改过的词，改掉一大半的整行标，只差空白和换行的不标。</summary>
    public static List<Span> Marks(string old, string now)
    {
        var (before, after) = (Merge.Lines(old), Merge.Lines(now));
        var starts = Starts(after, 1);
        var output = new List<Span>();
        foreach (var change in Merge.Changes(before, after))
        {
            if (change.New.IsEmpty) continue;
            var text = string.Join('\n', after[change.New.Start..change.New.End]);
            foreach (var part in Parts(string.Join('\n', before[change.Old.Start..change.Old.End]), text))
            {
                output.AddRange(Solid(text, part).Select(span => span.Shifted(starts[change.New.Start])));
            }
        }
        return output;
    }

    /// <summary>这几行里改过的，位置从这几行开头算起。</summary>
    private static List<Span> Parts(string old, string now)
    {
        var (before, after) = (Merge.Pieces(old), Merge.Pieces(now));
        var changes = Merge.Changes(before, after);
        var kept = after.Count - changes.Sum(change => change.New.Length);
        if (kept * 2 < Math.Max(before.Count, after.Count)) return [new Span(0, now.Length)];
        var starts = Starts(after, 0);
        return [.. changes.Select(change => new Span(starts[change.New.Start], starts[change.New.End]))];
    }

    /// <summary>一行一段，两头的空白去掉，剩不下字的不要。</summary>
    private static IEnumerable<Span> Solid(string text, Span range)
    {
        for (var at = range.Start; at < range.End;)
        {
            var end = text.IndexOf('\n', at, range.End - at);
            if (end < 0) end = range.End;
            var (first, last) = (at, end);
            while (first < last && IsBlank(text[first])) first++;
            while (last > first && IsBlank(text[last - 1])) last--;
            if (last > first) yield return new Span(first, last);
            at = end + 1;
        }
    }

    private static bool IsBlank(char letter) => letter is '\t' or '\r' or ' ' or '\u3000';

    private static int[] Starts(List<string> items, int gap)
    {
        var starts = new int[items.Count + 1];
        for (var at = 0; at < items.Count; at++) starts[at + 1] = starts[at] + items[at].Length + gap;
        return starts;
    }
}
