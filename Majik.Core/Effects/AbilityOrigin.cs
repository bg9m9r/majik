using Majik.Core.Abilities;
using Majik.Core.Cards;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1f, 707.2 — an ability or keyword an effect added to an object, and
/// the object that effect came from. The one origin answer of the engine: an
/// ability is native (no <see cref="AbilityOrigin"/>) when it is among the
/// object's copiable values (the printed card, or what a copy effect copied,
/// CR 707.2), and added otherwise (a layer 6 effect, a keyword counter, an
/// exception of a copy effect, CR 707.9b). Written by the layer pass as each
/// effect applies (<see cref="KeywordSet.Applying"/>), so every way an ability
/// is added reports through it, bespoke effects included.
/// </summary>
/// <param name="By">The source object of the effect that added it: the
/// permanent whose static ability does (equipment, an aura, an anthem), the
/// card whose spell or ability created the effect, the permanent itself for a
/// keyword counter on it. Null when the effect has no source object.</param>
public sealed record AbilityOrigin(ICard? By);

/// <summary>
/// What a layer pass says of where a permanent's abilities and keywords come
/// from (<see cref="ContinuousEffectsService.OriginsOf"/>). Anything not listed
/// is native.
/// </summary>
public sealed class AbilityOrigins
{
    /// <summary>Nothing is added: the origins of a card in a zone with no continuous effects.</summary>
    public static AbilityOrigins None { get; } = new(
        new Dictionary<string, AbilityOrigin>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<IAbility, AbilityOrigin>(ReferenceEqualityComparer.Instance));

    internal IReadOnlyDictionary<IAbility, AbilityOrigin> Objects => _objects;

    private readonly IReadOnlyDictionary<string, AbilityOrigin> _keywords;
    private readonly IReadOnlyDictionary<IAbility, AbilityOrigin> _objects;

    internal AbilityOrigins(
        IReadOnlyDictionary<string, AbilityOrigin> keywords, IReadOnlyDictionary<IAbility, AbilityOrigin> objects)
    {
        _keywords = keywords;
        _objects = objects;
    }

    /// <summary>The origin of keyword <paramref name="name"/>, or null when it is native
    /// (or the permanent has no such keyword).</summary>
    public AbilityOrigin? OfKeyword(string name) => _keywords.TryGetValue(name, out var origin) ? origin : null;

    /// <summary>The origin of an ability object on the permanent, or null when it is native.</summary>
    public AbilityOrigin? Of(IAbility ability) => _objects.TryGetValue(ability, out var origin) ? origin : null;
}

/// <summary>
/// The keywords of a working set (<see cref="PermanentCharacteristics.Keywords"/>)
/// and, for each one an effect added, where it came from. A set like any other
/// for every reader and writer; the layer pass sets <see cref="Applying"/> to
/// the effect it is applying, and a keyword that is new to the set takes that
/// origin. A keyword the set already has keeps its own: a keyword printed and
/// granted is native (CR 613.1f).
/// </summary>
public sealed class KeywordSet : ISet<string>, IReadOnlySet<string>
{
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, AbilityOrigin>? _added;
    private Dictionary<string, int>? _instances;

    /// <summary>Each keyword ability is a separate instance (CR 702.1), even when the set already has its name.</summary>
    internal void AddInstance(string name)
    {
        if (Add(name)) return;
        var count = InstancesOf(name);
        (_instances ??= new(StringComparer.OrdinalIgnoreCase))[name] = count + 1;
    }

    internal int InstancesOf(string name)
    {
        if (_instances is not null && _instances.TryGetValue(name, out var count)) return count;
        return Contains(name) ? 1 : 0;
    }

    /// <summary>The origin keywords added now take; null while the copiable values are made (native).</summary>
    public AbilityOrigin? Applying { get; set; }

    /// <summary>The keywords an effect added, with the origin of each.</summary>
    public IReadOnlyDictionary<string, AbilityOrigin> Added =>
        _added ?? (IReadOnlyDictionary<string, AbilityOrigin>)System.Collections.Immutable.ImmutableDictionary<string, AbilityOrigin>.Empty;

    /// <summary>Copies <paramref name="other"/>'s keywords and their origins.</summary>
    public void CopyFrom(KeywordSet other)
    {
        _names.UnionWith(other._names);
        if (other._instances is not null)
        {
            _instances ??= new(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, count) in other._instances) _instances[name] = count;
        }
        if (other._added is null) return;
        _added ??= new(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, origin) in other._added) _added[name] = origin;
    }

    public int Count => _names.Count;
    public bool IsReadOnly => false;

    public bool Add(string item)
    {
        if (!_names.Add(item)) return false;
        if (Applying is { } origin) (_added ??= new(StringComparer.OrdinalIgnoreCase))[item] = origin;
        return true;
    }

    void ICollection<string>.Add(string item) => Add(item);

    public void Clear()
    {
        _names.Clear();
        _added?.Clear();
        _instances?.Clear();
    }

    public bool Remove(string item)
    {
        _added?.Remove(item);
        _instances?.Remove(item);
        return _names.Remove(item);
    }

    public bool Contains(string item) => _names.Contains(item);

    public void UnionWith(IEnumerable<string> other)
    {
        foreach (var item in other) Add(item);
    }

    public void ExceptWith(IEnumerable<string> other)
    {
        foreach (var item in other.ToList()) Remove(item);
    }

    public void IntersectWith(IEnumerable<string> other)
    {
        var keep = other.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _names.Where(n => !keep.Contains(n)).ToList()) Remove(item);
    }

    public void SymmetricExceptWith(IEnumerable<string> other)
    {
        foreach (var item in other.ToList())
            if (!Remove(item)) Add(item);
    }

    public bool IsProperSubsetOf(IEnumerable<string> other) => _names.IsProperSubsetOf(other);
    public bool IsProperSupersetOf(IEnumerable<string> other) => _names.IsProperSupersetOf(other);
    public bool IsSubsetOf(IEnumerable<string> other) => _names.IsSubsetOf(other);
    public bool IsSupersetOf(IEnumerable<string> other) => _names.IsSupersetOf(other);
    public bool Overlaps(IEnumerable<string> other) => _names.Overlaps(other);
    public bool SetEquals(IEnumerable<string> other) => _names.SetEquals(other);
    public void CopyTo(string[] array, int arrayIndex) => _names.CopyTo(array, arrayIndex);
    public HashSet<string>.Enumerator GetEnumerator() => _names.GetEnumerator();
    IEnumerator<string> IEnumerable<string>.GetEnumerator() => _names.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _names.GetEnumerator();
}
