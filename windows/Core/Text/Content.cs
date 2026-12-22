namespace Markio.Text;

/// <summary>叶子块里的一行内容，去掉了前面的引用记号和缩进。</summary>
/// <param name="Pad">切开一个制表符时补上的空格。</param>
/// <param name="EndsLine">后面接着换行。表格里 <c>\|</c> 前后是同一行的两段。</param>
internal readonly record struct Segment(int From, int To, int Pad = 0, bool EndsLine = true);

/// <summary>几行内容接成一段，记着每个字原来在哪里。行和行之间是一个 <c>\n</c>，不管原来怎么换行。</summary>
internal sealed class Content
{
    private Pile<char> units;
    private Pile<(int At, int From)> places;

    /// <summary>上次找到了第几段。多半是从前往后问的，不用每次从头找。</summary>
    private int near;

    public Units Units => new(units.Raw, 0, units.Count);

    /// <summary>原文里本来就连着的，不用抄一遍。</summary>
    public static bool IsContiguous(ReadOnlySpan<Segment> segments, Units text)
    {
        for (var at = 0; at < segments.Length; at++)
        {
            if (segments[at].Pad > 0) return false;
            if (at == 0) continue;
            var before = segments[at - 1];
            if (!before.EndsLine || before.To + 1 != segments[at].From || text[before.To] != '\n') return false;
        }
        return true;
    }

    public void Fill(ReadOnlySpan<Segment> segments, Units text)
    {
        units.Clear();
        places.Clear();
        near = 0;
        foreach (var segment in segments)
        {
            units.AddRepeated(' ', segment.Pad);
            places.Add((units.Count, segment.From));
            units.AddRange(text.Slice(segment.From, segment.To));
            if (segment.EndsLine) units.Add('\n');
        }
    }

    /// <summary>第 <paramref name="at"/> 个字在原文里的位置。</summary>
    public int Origin(int at)
    {
        if (places.IsEmpty) return at;
        if (at < places[near].At) near = 0;
        if (near + 8 < places.Count && places[near + 8].At <= at)
        {
            var (low, high) = (near + 8, places.Count);
            while (high - low > 1)
            {
                var middle = (low + high) / 2;
                if (places[middle].At <= at) low = middle; else high = middle;
            }
            near = low;
        }
        while (near + 1 < places.Count && places[near + 1].At <= at) near++;
        return places[near].From + at - places[near].At;
    }
}
