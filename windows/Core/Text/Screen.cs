namespace Markio.Text;

/// <summary>某一次涂完以后屏幕上的样子。留着语法树就能算出来，不用把每一行都存一份。</summary>
/// <param name="select">空的是没在写，标记全收着。</param>
internal sealed class Screen(Document document, int ticket, Span? select)
{
    private readonly Chunk[] chunks = document.Chunks;
    private readonly int[] starts = document.Starts;
    private readonly Span? select = select;

    /// <summary>涂好以后又改过的一段，按现在的位置算。新打的字还没有样子，这一段总要重涂。</summary>
    private Span? touched;

    public int Ticket => ticket;

    public int Count => chunks.Length;

    /// <summary>涂好以后，<paramref name="range"/> 换成了 <paramref name="count"/> 个字。</summary>
    public void Edit(Span range, int count)
    {
        var old = touched ?? range;
        var end = Math.Max(old.End, range.End) - range.Length + count;
        touched = new Span(Math.Min(old.Start, range.Start), Math.Max(end, range.Start + count));
    }

    /// <summary>位置 <paramref name="place"/> 在第几块里。</summary>
    public int ChunkAt(int place) => starts.LastAt(place);

    /// <summary>位置 <paramref name="place"/> 在这一块的第几行。</summary>
    public int RowAt(int place, int chunk, Units text)
    {
        var (rows, low) = (Rows(chunk, text), 0);
        var high = rows.Length;
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            if (rows[middle].Start <= place - starts[chunk]) low = middle;
            else high = middle;
        }
        return low;
    }

    /// <summary>一块的每一行。没算过的才要原文，那一定是现在的这一份。</summary>
    public Look.Row[] Rows(int chunk, Units text) =>
        chunks[chunk].LookIn(text.Part(Math.Min(starts[chunk], text.Count), chunks[chunk].Length)).Rows;

    /// <summary>连着的空行里，挨着上一段和下一段的那两行只是间隔。文档开头和末尾的不算，光标要能停。</summary>
    public LineView Line(int chunk, int index, Units text)
    {
        var rows = Rows(chunk, text);
        var isGap = false;
        if (rows[index].IsBlank && !(chunk == 0 && index == 0) && !(chunk == chunks.Length - 1 && index == rows.Length - 1))
        {
            var before = index > 0 ? rows[index - 1].IsBlank : Rows(chunk - 1, text)[^1].IsBlank;
            isGap = !before || !(index + 1 < rows.Length ? rows[index + 1].IsBlank : Rows(chunk + 1, text)[0].IsBlank);
        }
        return new LineView(rows, index, starts[chunk], isGap);
    }

    /// <summary>以前那一次的一行。那时没轮到画的，原文已经不在了，算不出来，就是空的。</summary>
    private LineView? Past(int chunk, int index, Units text)
    {
        if (!chunks[chunk].IsPainted) return null;
        var rows = Rows(chunk, text);
        // 是不是间隔，还要看旁边的那一块。
        if (rows[index].IsBlank && (index == 0 && chunk > 0 && !chunks[chunk - 1].IsPainted
            || index + 1 == rows.Length && chunk + 1 < chunks.Length && !chunks[chunk + 1].IsPainted)) return null;
        return Line(chunk, index, text);
    }

    /// <summary>整篇。</summary>
    public Values<PaintLine> All(Units text)
    {
        var lines = new List<PaintLine>();
        for (var chunk = 0; chunk < chunks.Length; chunk++)
        {
            for (var index = 0; index < Rows(chunk, text).Length; index++) lines.Add(Line(chunk, index, text).Draw(select));
        }
        return new Values<PaintLine>([.. lines]);
    }

    /// <summary><paramref name="range"/> 碰到的几行。</summary>
    public Values<PaintLine> Within(Span range, Units text)
    {
        var lines = new List<PaintLine>();
        for (var chunk = ChunkAt(range.Start); chunk <= ChunkAt(range.End); chunk++)
        {
            var rows = Rows(chunk, text);
            for (var index = RowAt(Math.Max(range.Start, starts[chunk]), chunk, text); index < rows.Length; index++)
            {
                var own = starts[chunk] + rows[index].Start;
                // 篇末那个空行也要给出去。
                if (own >= range.End && own > range.Start && own < text.Count) break;
                lines.Add(Line(chunk, index, text).Draw(select));
            }
        }
        return new Values<PaintLine>([.. lines]);
    }

    /// <summary>涂好以后还没有改过。</summary>
    public bool IsFresh => touched is null;

    /// <summary>和 <paramref name="old"/> 那一次不一样的几行。</summary>
    public Values<PaintLine> Since(Screen old, Units text)
    {
        var (head, tail) = (chunks.AsSpan().CommonPrefixLength(old.chunks), 0);
        var most = Math.Min(chunks.Length, old.chunks.Length) - head;
        while (tail < most && chunks[^(tail + 1)] == old.chunks[^(tail + 1)]) tail++;
        var (middle, gone) = (new Span(head, chunks.Length - tail), new Span(head, old.chunks.Length - tail));

        // 没换过的块里，只有光标碰着的、挨着改动的、刚改过的可能不一样。
        var near = new SortedSet<int> { head - 1, middle.End };
        if (select is { } own) near.UnionWith([ChunkAt(own.Start), ChunkAt(own.End)]);
        if (old.select is { } other) near.UnionWith([Moved(old.ChunkAt(other.Start)), Moved(old.ChunkAt(other.End))]);
        if (old.touched is { } fresh)
        {
            for (var chunk = ChunkAt(fresh.Start); chunk <= ChunkAt(fresh.End); chunk++) near.Add(chunk);
        }

        var lines = new List<PaintLine>();
        foreach (var chunk in near)
        {
            if (chunk >= 0 && chunk < head) Compare(chunk, chunk, old, text, lines);
        }
        Compare(middle, gone, old, text, lines);
        foreach (var chunk in near)
        {
            if (chunk >= middle.End && chunk < chunks.Length) Compare(chunk, chunk - middle.End + gone.End, old, text, lines);
        }
        return new Values<PaintLine>([.. lines]);

        int Moved(int chunk) => chunk < gone.End ? chunk : chunk - gone.End + middle.End;
    }

    /// <summary>没换过的一块，<paramref name="twin"/> 是它原来在第几块。</summary>
    private void Compare(int chunk, int twin, Screen old, Units text, List<PaintLine> lines)
    {
        for (var index = 0; index < Rows(chunk, text).Length; index++)
        {
            var line = Line(chunk, index, text);
            if (old.IsTouched(line, this) || old.Past(twin, index, text) is not { } was || !line.Matches(was, select, old.select)) lines.Add(line.Draw(select));
        }
    }

    /// <summary>换过的几块。改动前面的行从头数，后面的从尾数，和原来的对着比。</summary>
    private void Compare(Span middle, Span gone, Screen old, Units text, List<PaintLine> lines)
    {
        // 有一块那时没画过，就数不出原来有几行，对不上号，整个重画。
        var isKnown = old.chunks.Skip(gone.Start).Take(gone.End - gone.Start).All(it => it.IsPainted);
        var (rows, olds) = (Listed(middle, text), isKnown ? old.Listed(gone, text) : []);
        for (var index = 0; index < rows.Count; index++)
        {
            var line = Line(rows[index].Chunk, rows[index].Row, text);
            if (!old.IsTouched(line, this))
            {
                var twin = old.touched is { } fresh && line.Start > fresh.End ? index - rows.Count + olds.Count : index;
                if (twin >= 0 && twin < olds.Count && old.Past(olds[twin].Chunk, olds[twin].Row, text) is { } was && line.Matches(was, select, old.select)) continue;
            }
            lines.Add(line.Draw(select));
        }
    }

    private List<(int Chunk, int Row)> Listed(Span range, Units text)
    {
        var all = new List<(int, int)>();
        for (var chunk = range.Start; chunk < range.End; chunk++)
        {
            for (var index = 0; index < Rows(chunk, text).Length; index++) all.Add((chunk, index));
        }
        return all;
    }

    /// <summary><paramref name="line"/> 是 <paramref name="now"/> 里的一行，是不是在这一次以后改过。</summary>
    private bool IsTouched(in LineView line, Screen now)
    {
        if (touched is not { } fresh || line.Start > fresh.End) return false;
        return line.End > fresh.Start || line.Block == now.starts[^1] && line.End == line.Block + now.chunks[^1].Length;
    }
}
