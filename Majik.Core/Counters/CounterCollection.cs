using Majik.Core.Game;
using Majik.Core.Layers;

namespace Majik.Core.Counters;

/// <summary>
/// Mutable counter bag attached to a permanent. Add/Remove/Count by type.
/// Cancellation between +1/+1 and -1/-1 (CR 704.5q) is performed by
/// <see cref="Majik.Core.Rules.StateBasedActions"/>, not here.
/// </summary>
public sealed class CounterCollection
{
    private readonly Dictionary<CounterType, int> _counts = new();

    // CR 613.7c — when the counters of each kind were last put on.
    private Dictionary<CounterType, Timestamp>? _since;

    /// <summary>
    /// CR 613.7c — the game's timestamp authority, wired by the object the
    /// counters are on; unset, the one of the game the current flow is in.
    /// </summary>
    internal Func<TimestampAuthority>? Stamps { get; set; }

    /// <summary>
    /// CR 613.7c — the timestamp of the counters of <paramref name="type"/>:
    /// each counter receives one as it is put on, and every counter of that
    /// kind already there receives the same one. No stamp when there is none.
    /// </summary>
    public Timestamp Since(CounterType type) =>
        _since is not null && _since.TryGetValue(type, out var stamp) ? stamp : default;

    /// <summary>
    /// CR 613 — optional hook the owning <see cref="Majik.Core.Cards.Permanent"/>
    /// wires to invalidate the continuous-effects memoization cache whenever
    /// the counter bag changes. The +1/+1 / -1/-1 P/T arithmetic is re-applied
    /// per-Compute (so it needs no invalidation), but counter COUNTS also gate
    /// other layered effects (Pelt Collector's trample at 3+ counters, etc.),
    /// which the cache must refresh. Null until wired; a no-op when unset.
    /// </summary>
    public Action? OnMutated { get; set; }

    public int Count(CounterType type) =>
        _counts.TryGetValue(type, out var n) ? n : 0;

    public void Add(CounterType type, int amount = 1)
    {
        if (amount <= 0) return;
        _counts[type] = Count(type) + amount;
        // CR 613.7c — stamped as it is put on; the others of its kind with it.
        (_since ??= new())[type] = (Stamps?.Invoke() ?? TimestampAuthority.Current).ForACounter();
        OnMutated?.Invoke();
    }

    public void Remove(CounterType type, int amount = 1)
    {
        if (amount <= 0) return;
        var cur = Count(type);
        var next = Math.Max(0, cur - amount);
        if (next == 0)
        {
            _counts.Remove(type);
            _since?.Remove(type);
        }
        else _counts[type] = next;
        OnMutated?.Invoke();
    }

    /// <summary>
    /// CR 122 — remove EVERY counter of every type from this permanent at
    /// once ("remove all counters from target creature" — Suncleanser's
    /// creature mode, Vampire Hexmage, Oko's food-ification, etc.). Returns
    /// the total number of counters removed across all types.
    /// </summary>
    public int Clear()
    {
        if (_counts.Count == 0) return 0;
        var total = _counts.Values.Sum();
        _counts.Clear();
        _since?.Clear();
        OnMutated?.Invoke();
        return total;
    }

    public IReadOnlyDictionary<CounterType, int> All => _counts;

    /// <summary>The same counts, for a simulated copy of the object: nothing is
    /// put on anything, so nothing is notified.</summary>
    internal CounterCollection Copy()
    {
        var copy = new CounterCollection();
        foreach (var (type, n) in _counts) copy._counts[type] = n;
        if (_since is { Count: > 0 }) copy._since = new(_since);
        return copy;
    }

    public bool HasAny => _counts.Values.Any(n => n > 0);
}
