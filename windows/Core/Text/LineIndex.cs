namespace Markio.Text;

/// <summary>每一行从哪里开始，位置和行号互换。行号从 0 数起，位置按 UTF-16 算。</summary>
/// <remarks>
/// 换行有 <c>\n</c>、<c>\r\n</c>、单独的 <c>\r</c> 三种。以换行结尾的，后面还有一行可以写字。
/// </remarks>
public sealed class LineIndex : IEquatable<LineIndex>
{
    private int[] starts;
    private int count;

    public LineIndex(string text) : this(text.AsSpan()) { }

    public LineIndex(ReadOnlySpan<char> text)
    {
        Length = text.Length;
        // 日志一行差不多一百个字，先照这个留地方，几十万行也不用搬几次。
        starts = new int[text.Length / 80 + 16];
        count = 1;
        Collect(text, 1, text.Length, ref starts, ref count);
    }

    private LineIndex(int[] starts, int count, int length) => (this.starts, this.count, Length) = (starts, count, length);

    /// <summary>至少有一行。</summary>
    public int Count => count;

    /// <summary>全篇多少个字。</summary>
    public int Length { get; private set; }

    /// <summary>位置在第几行。</summary>
    public int LineAt(int place) => After(place) - 1;

    /// <summary>这一行的开头。</summary>
    public int Start(int line) => starts.AsSpan(0, count)[line];

    /// <summary>这一行到哪里为止，含换行符。</summary>
    public Span Range(int line) => new(starts.AsSpan(0, count)[line], line + 1 < count ? starts[line + 1] : Length);

    /// <summary>头一个比 <paramref name="place"/> 靠后的行首是第几个。</summary>
    private int After(int place)
    {
        var at = Array.BinarySearch(starts, 0, count, place);
        return at >= 0 ? at + 1 : ~at;
    }

    /// <summary>给别的线程看的一份，以后再改也不会跟着变。</summary>
    public LineIndex Copy() => new(starts.AsSpan(0, count).ToArray(), count, Length);

    /// <summary>文字改过以后跟着改。<paramref name="text"/> 是改完的，几处从前往后排，位置按改之前的算。</summary>
    internal void Edit(ReadOnlySpan<Splice.Change> changes, ReadOnlySpan<char> text)
    {
        var (patches, fresh, shift) = (new List<Splice.Patch<int>>(changes.Length), new int[16], 0);
        var (end, seen) = (0, 0);
        foreach (var change in changes)
        {
            // 一处是不是行首，要看它前面一个字和后面一个字，所以两头都要重新看。
            var from = Math.Max(After(Math.Max(change.Range.Start, 1) - 1), end);
            var to = Math.Max(After(change.Range.End), from);
            var (start, found) = (change.Range.Start + shift, 0);
            Collect(text, Math.Max(start, 1), start + change.Count, ref fresh, ref found);
            // 两处挨着的，中间那个行首只算一次。
            var skip = found > 0 && fresh[0] == seen ? 1 : 0;
            if (found > 0) seen = fresh[found - 1];
            patches.Add(new Splice.Patch<int>(new Span(from, to), fresh[skip..found]));
            end = to;
            shift += change.Count - change.Range.Length;
        }
        Length += shift;
        Splice.Put(ref starts, ref count, patches, 64);
        // 每一处后面的都跟着挪，中间的一段只加一次。
        var (at, grown, step) = (0, 0, 0);
        for (var index = 0; index < patches.Count; index++)
        {
            var patch = patches[index];
            var next = patch.Range.Start + grown;
            Shift(starts.AsSpan(at, next - at), step);
            at = next + patch.New.Length;
            grown += patch.New.Length - patch.Range.Length;
            step += changes[index].Count - changes[index].Range.Length;
        }
        Shift(starts.AsSpan(at, count - at), step);
    }

    private static void Shift(Span<int> starts, int step)
    {
        if (step == 0) return;
        foreach (ref var start in starts) start += step;
    }

    /// <summary><paramref name="from"/> 到 <paramref name="to"/>（两头都算）哪些位置是一行的开头，接在 <paramref name="found"/> 后面。</summary>
    private static void Collect(ReadOnlySpan<char> text, int from, int to, ref int[] found, ref int count)
    {
        to = Math.Min(to, text.Length);
        for (var at = from; at <= to; at++)
        {
            var next = text[(at - 1)..to].IndexOfAny('\n', '\r');
            if (next < 0) return;
            at += next;
            // 一对 \r\n 中间不算。
            if (text[at - 1] == '\r' && at < text.Length && text[at] == '\n') continue;
            if (count == found.Length) Array.Resize(ref found, count * 2);
            found[count++] = at;
        }
    }

    public bool Equals(LineIndex? other) => other is not null && Length == other.Length && starts.AsSpan(0, count).SequenceEqual(other.starts.AsSpan(0, other.count));

    public override bool Equals(object? other) => Equals(other as LineIndex);

    public override int GetHashCode() => HashCode.Combine(Length, count);
}
