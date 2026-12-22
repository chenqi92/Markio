namespace Markio.Text;

/// <summary>
/// 会长的数组，能直接改里面的结构体。没放过东西就不占内存：一篇里有成千上万块，多数块里大半的表都是空的。
/// </summary>
/// <remarks>自己是结构体，只当字段用，抄一份出去再加东西，两边就不一样了。</remarks>
internal struct Pile<T>
{
    private T[]? items;

    public int Count { get; private set; }

    public readonly bool IsEmpty => Count == 0;

    public readonly ref T this[int at] => ref items.AsSpan(0, Count)[at];

    public readonly ref T Last => ref items.AsSpan(0, Count)[Count - 1];

    public readonly Span<T> All => items.AsSpan(0, Count);

    /// <summary>底下的数组，<see cref="Count"/> 以后的不能看。再加东西可能就换了一个。</summary>
    public readonly T[] Raw => items ?? [];

    public void Add(T item)
    {
        Reserve(Count + 1);
        items![Count++] = item;
    }

    public void AddRange(ReadOnlySpan<T> more)
    {
        if (more.IsEmpty) return;
        Reserve(Count + more.Length);
        more.CopyTo(items.AsSpan(Count));
        Count += more.Length;
    }

    public void AddRepeated(T item, int times)
    {
        for (var left = times; left > 0; left--) Add(item);
    }

    /// <summary>拿走最后一个。</summary>
    public T Pop()
    {
        var last = Last;
        Cut(Count - 1);
        return last;
    }

    /// <summary>只留前面 <paramref name="count"/> 个。</summary>
    public void Cut(int count)
    {
        items.AsSpan(count, Count - count).Clear();
        Count = count;
    }

    public void Clear() => Cut(0);

    /// <summary>不会再长了，多出来的地方还回去。</summary>
    public void Trim()
    {
        if (items is not null && items.Length > Count) items = Count == 0 ? null : items[..Count];
    }

    /// <summary>排好，一样大的保持原来的先后。多半本来就是排好的。</summary>
    public void Sort(Comparison<T> compare)
    {
        var sorted = 1;
        while (sorted < Count && compare(items![sorted - 1], items[sorted]) <= 0) sorted++;
        if (sorted < Count) All.ToArray().Order(Comparer<T>.Create(compare)).ToArray().CopyTo(items!, 0);
    }

    private void Reserve(int count)
    {
        if (items is null) items = new T[Math.Max(count, 4)];
        else if (items.Length < count) Array.Resize(ref items, Math.Max(count, items.Length * 2));
    }
}
