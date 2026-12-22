namespace Markio.Text;

/// <summary>全篇写了哪些定义：引用式链接和脚注。</summary>
internal sealed class Names
{
    public Dictionary<string, Target> Links { get; } = new(Fold.Comparer.It);
    public HashSet<string> Notes { get; } = new(Fold.Comparer.It);

    /// <summary>哪些名字不一样了，脚注的前面带 <c>^</c>。</summary>
    public static HashSet<string> Difference(Names old, Names now)
    {
        var changed = new HashSet<string>(Fold.Comparer.It);
        foreach (var (name, target) in old.Links)
        {
            if (now.Links.GetValueOrDefault(name) != target) changed.Add(name);
        }
        foreach (var name in now.Links.Keys)
        {
            if (!old.Links.ContainsKey(name)) changed.Add(name);
        }
        foreach (var name in old.Notes)
        {
            if (!now.Notes.Contains(name)) changed.Add("^" + name);
        }
        foreach (var name in now.Notes)
        {
            if (!old.Notes.Contains(name)) changed.Add("^" + name);
        }
        return changed;
    }
}

internal static class Places
{
    /// <summary>从小到大排好的，最后一个不超过 <paramref name="value"/> 的在第几个。</summary>
    public static int LastAt(this int[] places, int value)
    {
        var (low, high) = (0, places.Length);
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            if (places[middle] <= value) low = middle;
            else high = middle;
        }
        return low;
    }
}
