namespace Markio.Text;

/// <summary>比较两份的先后顺序，找出不一样的地方。</summary>
internal static class Difference
{
    /// <summary>一处不一样：旧的这几项换成了新的那几项。</summary>
    public readonly record struct Change(Span Old, Span New);

    public static List<Change> Between<T>(IReadOnlyList<T> old, IReadOnlyList<T> now, IEqualityComparer<T> comparer) where T : notnull
    {
        // 换成编号再比，长行只比一次。
        var numbers = new Dictionary<T, int>(comparer);
        var (a, b) = (Number(old), Number(now));
        var pairs = new List<(int, int)>();
        Match(a, b, new Span(0, a.Length), new Span(0, b.Length), pairs);
        pairs.Add((a.Length, b.Length));
        var (changes, i, j) = (new List<Change>(), 0, 0);
        foreach (var (x, y) in pairs)
        {
            if (x > i || y > j) changes.Add(new Change(new Span(i, x), new Span(j, y)));
            (i, j) = (x + 1, y + 1);
        }
        return changes;

        int[] Number(IReadOnlyList<T> items)
        {
            var codes = new int[items.Count];
            for (var at = 0; at < codes.Length; at++)
            {
                if (!numbers.TryGetValue(items[at], out codes[at])) numbers.Add(items[at], codes[at] = numbers.Count);
            }
            return codes;
        }
    }

    /// <summary>找出两边对得上的，按顺序放进 <paramref name="pairs"/>。先认两边都只出现一次的，免得拿空行这些去凑。</summary>
    private static void Match(int[] a, int[] b, Span old, Span now, List<(int, int)> pairs)
    {
        var (i, j, x, y) = (old.Start, now.Start, old.End, now.End);
        while (i < x && j < y && a[i] == b[j]) pairs.Add((i++, j++));
        while (i < x && j < y && a[x - 1] == b[y - 1]) (x, y) = (x - 1, y - 1);
        if (i < x && j < y)
        {
            var anchors = Anchors(a, b, new Span(i, x), new Span(j, y));
            if (anchors.Count == 0) AddShortest(a, b, new Span(i, x), new Span(j, y), pairs);
            else
            {
                foreach (var (p, q) in anchors)
                {
                    Match(a, b, new Span(i, p), new Span(j, q), pairs);
                    pairs.Add((p, q));
                    (i, j) = (p + 1, q + 1);
                }
                Match(a, b, new Span(i, x), new Span(j, y), pairs);
            }
        }
        while (x < old.End) pairs.Add((x++, y++));
    }

    /// <summary>两边都只出现一次、先后也一致的。</summary>
    private static List<(int, int)> Anchors(int[] a, int[] b, Span old, Span now)
    {
        var (there, here) = (new Dictionary<int, int>(), new Dictionary<int, int>());
        for (var j = now.Start; j < now.End; j++)
        {
            if (!there.TryAdd(b[j], j)) there[b[j]] = -1;
        }
        for (var i = old.Start; i < old.End; i++) here[a[i]] = here.GetValueOrDefault(a[i]) + 1;
        // 最长的一串递增。
        var (piles, nodes) = (new List<int>(), new List<(int I, int J, int Below)>());
        for (var i = old.Start; i < old.End; i++)
        {
            if (here[a[i]] != 1 || there.GetValueOrDefault(a[i], -1) is not (>= 0 and var j)) continue;
            var (low, high) = (0, piles.Count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (nodes[piles[middle]].J < j) low = middle + 1;
                else high = middle;
            }
            nodes.Add((i, j, low > 0 ? piles[low - 1] : -1));
            if (low == piles.Count) piles.Add(nodes.Count - 1);
            else piles[low] = nodes.Count - 1;
        }
        var output = new List<(int, int)>();
        for (var at = piles.Count > 0 ? piles[^1] : -1; at >= 0; at = nodes[at].Below) output.Add((nodes[at].I, nodes[at].J));
        output.Reverse();
        return output;
    }

    /// <summary>没有只出现一次的，老老实实比。太大的算整段换掉，细比没有意义还很慢。</summary>
    private static void AddShortest(int[] a, int[] b, Span old, Span now, List<(int, int)> pairs)
    {
        if (old.Length + now.Length > 4_000) return;
        var found = new Myers(a[old.Start..old.End], b[now.Start..now.End]);
        var (i, j) = (0, 0);
        while (true)
        {
            while (i < old.Length && found.IsGone[i]) i++;
            while (j < now.Length && found.IsNew[j]) j++;
            if (i == old.Length || j == now.Length) return;
            pairs.Add((old.Start + i++, now.Start + j++));
        }
    }
}
