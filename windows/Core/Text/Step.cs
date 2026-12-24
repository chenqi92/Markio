namespace Markio.Text;

/// <summary>一次改动。几处从前往后排，位置都按改之前的算。</summary>
internal sealed class Step(List<Step.Patch> patches)
{
    public readonly record struct Patch(int At, string Old, string New)
    {
        public Span Range => new(At, At + Old.Length);

        /// <summary>多了几个字。</summary>
        public int Grown => New.Length - Old.Length;
    }

    public List<Patch> Patches { get; private set; } = patches;

    /// <summary>改之前、改之后光标都在哪里。空的是没说，就放在最后一处改动的后面。</summary>
    public Values<Span> Before { get; init; }
    public Values<Span> After { get; private set; }

    public Step(List<Patch> patches, Values<Span> before, Values<Span> after) : this(patches) => (Before, After) = (before, after);

    /// <summary>补在上一步后面的，撤销、重做的时候一起走，不停在两步中间。</summary>
    public bool IsTied { get; init; }

    /// <summary>改之前、改之后各是哪一份文字，见 <see cref="Draft.State"/>。</summary>
    public (long From, long To) States { get; set; }

    /// <summary>改回去要怎么改。</summary>
    public Step Inverse
    {
        get
        {
            var (back, shift) = (new List<Patch>(Patches.Count), 0);
            foreach (var patch in Patches)
            {
                back.Add(new Patch(patch.At + shift, patch.New, patch.Old));
                shift += patch.Grown;
            }
            return new Step(back, After, Before) { States = (States.To, States.From) };
        }
    }

    /// <summary>给界面照着改的：从后往前排。</summary>
    public Values<TextEdit> Edits
    {
        get
        {
            var edits = new TextEdit[Patches.Count];
            for (var at = 0; at < edits.Length; at++) edits[^(at + 1)] = new TextEdit(Patches[at].Range, Patches[at].New);
            return new Values<TextEdit>(edits);
        }
    }

    /// <summary>改完以后光标都在哪里。</summary>
    public Values<Span> Carets => After.Count > 0 ? After : [Span.At(Patches.Count > 0 ? Patches[^1].At + Patches[^1].New.Length + Patches[..^1].Sum(it => it.Grown) : 0)];

    /// <summary>占多少地方。</summary>
    public int Weight => Patches.Sum(it => it.Old.Length + it.New.Length);

    /// <summary>接着打的字并进来，几个光标就一处接一处。有一处碰不到一起就是 <c>false</c>。</summary>
    public bool Join(Step next)
    {
        if (Patches.Count != next.Patches.Count) return false;
        var (joined, shift, edge) = (new List<Patch>(Patches.Count), 0, 0);
        for (var index = 0; index < Patches.Count; index++)
        {
            var (last, patch) = (Patches[index], next.Patches[index]);
            var start = last.At + shift;
            var end = start + last.New.Length;
            // 往前删到上一处里面去了，也分不清是谁的。
            if (patch.At < edge || patch.At > end || patch.Range.End < start) return false;
            if (index + 1 < Patches.Count && patch.Range.End > Patches[index + 1].At + shift + last.Grown) return false;
            var (before, after) = (Math.Max(0, start - patch.At), Math.Max(0, patch.Range.End - end));
            joined.Add(new Patch(
                last.At - before,
                patch.Old[..before] + last.Old + patch.Old[^after..],
                last.New[..Math.Max(0, patch.At - start)] + patch.New + last.New[^Math.Max(0, end - patch.Range.End)..]));
            (shift, edge) = (shift + last.Grown, Math.Max(end, patch.Range.End));
        }
        (Patches, After, States) = (joined, next.After, (States.From, next.States.To));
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
        // 只拆到知道太长为止，几十兆的不用整个拆成字。
        var (a, b) = (Graphemes.Split(old, Most + 1), Graphemes.Split(now, Most + 1));
        if (a.Count == 0 || b.Count == 0 || Math.Max(a.Count, b.Count) > Most)
        {
            patches.Add(new Patch(place, old, now));
            return;
        }
        var merged = new List<Difference.Change>();
        foreach (var change in Difference.Between(a, b, StringComparer.Ordinal))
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
