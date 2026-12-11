using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// CR 603.10a / 608.2h — the last known information of one game, by
/// <see cref="ObjectRef"/>. The Zone setter adds an object as it leaves the
/// battlefield or the stack, or as a permanent card is exiled from a graveyard. As a turn begins, what is neither of that turn nor
/// still referred to is dropped (<see cref="KeepOnly"/>).
/// </summary>
internal sealed class LastKnownStore
{
    private readonly Dictionary<ObjectRef, ObjectSnapshot> _snapshots = new();

    // Per card, the object that left last, for a caller that names none
    // (UnnamedObjectView).
    private readonly Dictionary<Guid, ObjectSnapshot> _latestPermanent = new();
    private readonly Dictionary<Guid, ObjectSnapshot> _latestCast = new();

    public int Count => _snapshots.Count;

    public void Record(ObjectSnapshot snapshot)
    {
        _snapshots[snapshot.Ref] = snapshot;
        if (snapshot.Zone == ZoneType.Battlefield) _latestPermanent[snapshot.Ref.CardId] = snapshot;
        // A permanent spell that resolves is the permanent, which has its cast
        // information itself (CR 400.7d).
        if (snapshot.Zone == ZoneType.Battlefield || (snapshot.Zone == ZoneType.Stack && snapshot.MovedTo != ZoneType.Battlefield))
        {
            _latestCast[snapshot.Ref.CardId] = snapshot;
        }
    }

    internal IReadOnlyDictionary<ObjectRef, ObjectNames>? DepartedNames()
    {
        Dictionary<ObjectRef, ObjectNames>? names = null;
        foreach (var (reference, snapshot) in _snapshots)
            if (snapshot.Zone is ZoneType.Battlefield or ZoneType.Stack)
                (names ??= new()).Add(reference, snapshot.Names);
        return names;
    }

    public ObjectSnapshot? Of(ObjectRef reference) => _snapshots.GetValueOrDefault(reference);

    public ObjectSnapshot? LatestPermanent(Guid cardId) => _latestPermanent.GetValueOrDefault(cardId);

    public ObjectSnapshot? LatestCast(Guid cardId) => _latestCast.GetValueOrDefault(cardId);

    /// <summary>CR 732.1 — drop what was recorded of the card from
    /// <paramref name="present"/> on: the objects a reversed attempt to cast
    /// made, which never were.</summary>
    public void ForgetFrom(ObjectRef present)
    {
        var made = _snapshots.Keys
            .Where(r => r.CardId == present.CardId && r.Incarnation >= present.Incarnation)
            .ToList();
        foreach (var reference in made) _snapshots.Remove(reference);
    }

    /// <summary>CR 732.1 — a reversed attempt to cast left no object behind.</summary>
    public void RestoreLatestCast(Guid cardId, ObjectSnapshot? latest)
    {
        if (latest is null) _latestCast.Remove(cardId);
        else _latestCast[cardId] = latest;
    }

    /// <summary>Drop every record whose object is not in <paramref name="held"/>.</summary>
    public void KeepOnly(IReadOnlySet<ObjectRef> held)
    {
        foreach (var reference in _snapshots.Keys.Where(r => !held.Contains(r)).ToList()) _snapshots.Remove(reference);
        Forget(_latestPermanent);
        Forget(_latestCast);

        void Forget(Dictionary<Guid, ObjectSnapshot> latest)
        {
            foreach (var (cardId, snapshot) in latest.ToList())
            {
                if (!_snapshots.ContainsKey(snapshot.Ref)) latest.Remove(cardId);
            }
        }
    }

    /// <summary>The records of <paramref name="source"/> for a simulated copy of
    /// its game, each of the copy's own object (<paramref name="copyOf"/>): a
    /// record of an object in no zone (a face-down permanent that died, a token
    /// that has ceased to exist) is of the copy's object for it.</summary>
    public void CopyFrom(
        LastKnownStore source,
        Func<Card, Card> copyOf,
        IReadOnlyDictionary<Players.Player, Players.Player> players, Simulation.SimRebinder rebinder)
    {
        var copies = new Dictionary<ObjectSnapshot, ObjectSnapshot>(ReferenceEqualityComparer.Instance);
        foreach (var snapshot in source._snapshots.Values)
        {
            var copy = snapshot.CopyFor(copyOf, players, rebinder);
            copies[snapshot] = copy;
            _snapshots[copy.Ref] = copy;
        }

        Carry(source._latestPermanent, _latestPermanent);
        Carry(source._latestCast, _latestCast);

        void Carry(Dictionary<Guid, ObjectSnapshot> from, Dictionary<Guid, ObjectSnapshot> into)
        {
            foreach (var (cardId, snapshot) in from)
            {
                if (copies.TryGetValue(snapshot, out var copy)) into[cardId] = copy;
            }
        }
    }
}
