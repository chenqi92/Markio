using Markio.Text;

namespace Markio.Writing;

/// <summary>
/// 样子可以一层套一层：链接里的粗体两样都要。界面那边一段字只能有一种样子，在这里合好。
/// </summary>
internal sealed class Mixer(int length)
{
    private readonly record struct Layer(Span Range, Func<TextLook, TextLook> Change);

    private readonly List<Layer> layers = [];

    /// <summary>后加的盖在先加的上面。</summary>
    public void Add(Span range, Func<TextLook, TextLook> change)
    {
        range = new Span(Math.Clamp(range.Start, 0, length), Math.Clamp(range.End, 0, length));
        if (!range.IsEmpty) layers.Add(new Layer(range, change));
    }

    public void Hide(Span range) => Add(range, look => look with { IsHidden = true });

    /// <summary>和 <paramref name="ground"/> 不一样的几段，按先后排好，互不重叠。</summary>
    public Values<Dressed> Mix(TextLook ground)
    {
        if (layers.Count == 0) return default;
        var turns = new List<(int At, int Layer, bool IsStart)>(layers.Count * 2);
        for (var at = 0; at < layers.Count; at++)
        {
            turns.Add((layers[at].Range.Start, at, true));
            turns.Add((layers[at].Range.End, at, false));
        }
        turns.Sort((one, two) => one.At.CompareTo(two.At));
        var runs = new List<Dressed>();
        var live = new SortedSet<int>();
        var last = 0;
        foreach (var (at, layer, isStart) in turns)
        {
            if (at > last && live.Count > 0) Put(runs, new Span(last, at), live, ground);
            last = at;
            if (isStart) live.Add(layer);
            else live.Remove(layer);
        }
        return [.. runs];
    }

    private void Put(List<Dressed> runs, Span range, SortedSet<int> live, TextLook ground)
    {
        var look = ground;
        foreach (var layer in live) look = layers[layer].Change(look);
        if (look == ground) return;
        // 挨着的两段一个样子，并成一段。
        if (runs.Count > 0 && runs[^1] is var before && before.Look == look && before.Range.End == range.Start) runs[^1] = before with { Range = before.Range with { End = range.End } };
        else runs.Add(new Dressed(range, look));
    }

    /// <summary>从一行里截一段出来，位置从这一段算起。</summary>
    public static Values<Dressed> Cut(Values<Dressed> runs, Span range, TextLook ground)
    {
        var cut = new List<Dressed>();
        var last = range.Start;
        void Ground(int until)
        {
            if (until > last) cut.Add(new Dressed(new Span(last - range.Start, until - range.Start), ground));
        }
        foreach (var run in runs)
        {
            var (start, end) = (Math.Max(run.Range.Start, range.Start), Math.Min(run.Range.End, range.End));
            if (start >= end) continue;
            Ground(start);
            cut.Add(new Dressed(new Span(start - range.Start, end - range.Start), run.Look));
            last = end;
        }
        Ground(range.End);
        return [.. cut];
    }
}
