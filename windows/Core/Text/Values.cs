using System.Collections;
using System.Runtime.CompilerServices;

namespace Markio.Text;

/// <summary>
/// 只读的一列，按内容比较。放在 record 里，两份一样的才真的相等，不用每个类型自己写一遍。
/// </summary>
[CollectionBuilder(typeof(Values), nameof(Values.Create))]
public readonly struct Values<T>(T[]? items) : IReadOnlyList<T>, IEquatable<Values<T>>
{
    private readonly T[]? items = items;

    public int Count => items?.Length ?? 0;

    public T this[int at] => items![at];

    public ReadOnlySpan<T> All => items;

    public bool Equals(Values<T> other) => ReferenceEquals(items, other.items) || All.SequenceEqual(other.All);

    public override bool Equals(object? other) => other is Values<T> values && Equals(values);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in All) hash.Add(item);
        return hash.ToHashCode();
    }

    public static bool operator ==(Values<T> one, Values<T> other) => one.Equals(other);

    public static bool operator !=(Values<T> one, Values<T> other) => !one.Equals(other);

    public ReadOnlySpan<T>.Enumerator GetEnumerator() => All.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => (items ?? []).AsEnumerable().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => (items ?? []).GetEnumerator();

    public override string ToString() => $"[{string.Join(", ", items ?? [])}]";
}

public static class Values
{
    public static Values<T> Create<T>(ReadOnlySpan<T> items) => new(items.IsEmpty ? null : items.ToArray());
}
