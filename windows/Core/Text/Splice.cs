namespace Markio.Text;

/// <summary>一个会长的数组里几处一起换，中间的每一段只挪一次。</summary>
internal static class Splice
{
    /// <summary><paramref name="Range"/> 换成了多少个。</summary>
    public readonly record struct Change(Span Range, int Count);

    /// <param name="Range">按换之前的位置算。</param>
    public readonly record struct Patch<T>(Span Range, ReadOnlyMemory<T> New);

    /// <param name="patches">从前往后排，互不重叠。</param>
    /// <param name="spare">放不下要换大的时候，多留多少地方。</param>
    public static void Put<T>(ref T[] items, ref int count, IReadOnlyList<Patch<T>> patches, int spare)
    {
        var total = 0;
        foreach (var patch in patches) total += patch.New.Length - patch.Range.Length;
        if (total == 0 && patches.Count == 0) return;
        var (old, grown) = (count, count + total);
        if (grown > items.Length)
        {
            var bigger = new T[grown + grown / 8 + spare];
            var (from, to) = (0, 0);
            foreach (var patch in patches)
            {
                items.AsSpan(from, patch.Range.Start - from).CopyTo(bigger.AsSpan(to));
                to += patch.Range.Start - from;
                patch.New.Span.CopyTo(bigger.AsSpan(to));
                (from, to) = (patch.Range.End, to + patch.New.Length);
            }
            items.AsSpan(from, old - from).CopyTo(bigger.AsSpan(to));
            (items, count) = (bigger, grown);
            return;
        }
        // 先从前往后把往前挪的几段搬好，再从后往前搬往后挪的，谁也盖不住谁。
        var all = items.AsSpan();
        var shift = 0;
        for (var index = 0; index <= patches.Count; index++)
        {
            var (from, to) = Gap(patches, index, old);
            if (shift < 0) all[from..to].CopyTo(all[(from + shift)..]);
            if (index < patches.Count) shift += patches[index].New.Length - patches[index].Range.Length;
        }
        for (var index = patches.Count; index >= 0; index--)
        {
            var (from, to) = Gap(patches, index, old);
            if (shift > 0) all[from..to].CopyTo(all[(from + shift)..]);
            if (index > 0) shift -= patches[index - 1].New.Length - patches[index - 1].Range.Length;
        }
        foreach (var patch in patches)
        {
            patch.New.Span.CopyTo(all[(patch.Range.Start + shift)..]);
            shift += patch.New.Length - patch.Range.Length;
        }
        count = grown;
    }

    /// <summary>第 <paramref name="index"/> 处前面没动过的那一段。</summary>
    private static (int From, int To) Gap<T>(IReadOnlyList<Patch<T>> patches, int index, int count) =>
        (index > 0 ? patches[index - 1].Range.End : 0, index < patches.Count ? patches[index].Range.Start : count);
}
