using System.Collections;
using System.Collections.Immutable;

namespace Majik.Core.Definitions;

/// <summary>
/// An immutable sequence with structural equality: two sequences are equal when
/// they hold equal items in the same order. A definition is a tree of records
/// compared by value (a mutation, or "the definition equals what the reader
/// emits"), and a plain <see cref="ImmutableArray{T}"/> compares by reference.
/// </summary>
public readonly struct Seq<T> : IReadOnlyList<T>, IEquatable<Seq<T>>
{
    private readonly ImmutableArray<T> _items;

    public Seq(IEnumerable<T> items) => _items = items.ToImmutableArray();

    public Seq(ImmutableArray<T> items) => _items = items;

    public static Seq<T> Empty => default;

    private ImmutableArray<T> Items => _items.IsDefault ? ImmutableArray<T>.Empty : _items;

    public int Count => Items.Length;

    public T this[int index] => Items[index];

    public bool Equals(Seq<T> other)
    {
        var a = Items;
        var b = other.Items;
        if (a.Length != b.Length) return false;
        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < a.Length; i++)
            if (!comparer.Equals(a[i], b[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is Seq<T> other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in Items) hash.Add(item);
        return hash.ToHashCode();
    }

    public static bool operator ==(Seq<T> left, Seq<T> right) => left.Equals(right);

    public static bool operator !=(Seq<T> left, Seq<T> right) => !left.Equals(right);

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public override string ToString() => "[" + string.Join(", ", Items) + "]";
}

/// <summary>Builds a <see cref="Seq{T}"/>.</summary>
public static class Seq
{
    public static Seq<T> Of<T>(params T[] items) => new(items);
}
