namespace Markio.Text;

/// <summary>一次改动。几处从前往后排，位置都按改之前的算。</summary>
internal sealed class Step(params List<Step.Patch> patches)
{
    public readonly record struct Patch(int At, string Old, string New)
    {
        public Span Range => new(At, At + Old.Length);
    }

    public List<Patch> Patches => patches;

    /// <summary>改回去要怎么改。</summary>
    public Step Inverse
    {
        get
        {
            var (back, shift) = (new List<Patch>(patches.Count), 0);
            foreach (var patch in patches)
            {
                back.Add(new Patch(patch.At + shift, patch.New, patch.Old));
                shift += patch.New.Length - patch.Old.Length;
            }
            return new Step(back);
        }
    }

    /// <summary>给界面照着改的：从后往前排。</summary>
    public Values<TextEdit> Edits => [.. patches.AsEnumerable().Reverse().Select(it => new TextEdit(it.Range, it.New))];

    /// <summary>改完以后，光标放在最后一处的后面。</summary>
    public Span Caret => Span.At(patches.Count > 0 ? patches[^1].At + patches[^1].New.Length + patches[..^1].Sum(it => it.New.Length - it.Old.Length) : 0);

    /// <summary>接着打的字并进来。碰不到一起就是 <c>false</c>。</summary>
    public bool Join(in Patch next)
    {
        if (patches.Count != 1) return false;
        var last = patches[0];
        var end = last.At + last.New.Length;
        if (next.At > end || next.Range.End < last.At) return false;
        var (before, after) = (Math.Max(0, last.At - next.At), Math.Max(0, next.Range.End - end));
        patches[0] = new Patch(
            Math.Min(last.At, next.At),
            next.Old[..before] + last.Old + next.Old[^after..],
            last.New[..Math.Max(0, next.At - last.At)] + next.New + last.New[^Math.Max(0, end - next.Range.End)..]);
        return true;
    }

    /// <summary>两处之间至少隔这么多个没变的字才算两处，不然一句话会被拆得零零碎碎。</summary>
    private const int Apart = 3;

    /// <summary>逐字比的耗时随长度涨得快，超过这么多字就整块换。</summary>
    private const int Most = 3000;

    /// <summary>从 <paramref name="old"/> 到 <paramref name="now"/> 的最小改动：先一行行地比，变了的几行里再一个字一个字地比。</summary>
    public static Step Between(string old, string now)
    {
        var (a, b) = (Lines(old), Lines(now));
        var (patches, at, place) = (new List<Patch>(), 0, 0);
        foreach (var change in Difference.Between(a, b, StringComparer.Ordinal))
        {
            while (at < change.Old.Start) place += a[at++].Length;
            var gone = string.Concat(a[change.Old.Start..change.Old.End]);
            AddClosely(gone, string.Concat(b[change.New.Start..change.New.End]), place, patches);
            place += gone.Length;
            at = change.Old.End;
        }
        return new Step(patches);
    }

    /// <summary>含换行符。</summary>
    private static List<string> Lines(string text)
    {
        var (lines, start) = (new List<string>(), 0);
        while (start < text.Length)
        {
            var end = text.IndexOf('\n', start) + 1;
            if (end == 0) end = text.Length;
            lines.Add(text[start..end]);
            start = end;
        }
        return lines;
    }

    private static void AddClosely(string old, string now, int place, List<Patch> patches)
    {
        var (a, b) = (Graphemes.Split(old), Graphemes.Split(now));
        var isWhole = a.Count == 0 || b.Count == 0 || Math.Max(a.Count, b.Count) > Most;
        var merged = new List<Difference.Change>();
        foreach (var change in isWhole ? [new(new Span(0, a.Count), new Span(0, b.Count))] : Difference.Between(a, b, StringComparer.Ordinal))
        {
            if (merged.Count > 0 && merged[^1] is var last && change.Old.Start - last.Old.End < Apart
                && !a[last.Old.End..change.Old.Start].Exists(IsNewline))
            {
                merged[^1] = new Difference.Change(new Span(last.Old.Start, change.Old.End), new Span(last.New.Start, change.New.End));
            }
            else merged.Add(change);
        }
        var at = 0;
        foreach (var change in merged)
        {
            while (at < change.Old.Start) place += a[at++].Length;
            var gone = string.Concat(a[change.Old.Start..change.Old.End]);
            patches.Add(new Patch(place, gone, string.Concat(b[change.New.Start..change.New.End])));
            place += gone.Length;
            at = change.Old.End;
        }
    }

    private static bool IsNewline(string letter) => letter[0] is '\n' or '\r' or '\v' or '\f' or '\x85' or '\u2028' or '\u2029';
}
