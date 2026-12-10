using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Game;

/// <summary>Physical identity across seeded rebuilds. Setup collections have independent slots per seat.
/// Created objects have a game-local creation sequence. A key stays with a card across zone changes.</summary>
public sealed record ReplayInstanceKey(int? Seat, string Collection, int Slot, int Output = 0);

internal sealed class ReplayInstances
{
    private readonly Dictionary<Guid, ReplayInstanceKey> _keys = [];
    private readonly Dictionary<(int, string), int> _slots = [];
    private int _nextCreation;
    private Dictionary<Guid, ReplayInstanceKey>? _snapshot;
    private Dictionary<ReplayInstanceKey, List<Guid>>? _idsByKey;

    internal void Setup(Game game, Player owner, ICard card, string collection)
    {
        if (For(card) is not null) return;
        var seat = Enumerable.Range(0, game.PlayersAsSetUp.Count).First(i => game.PlayersAsSetUp[i] == owner);
        var group = (seat, collection);
        var slot = _slots.GetValueOrDefault(group);
        _slots[group] = slot + 1;
        Register(PhysicalId(card), new(seat, collection, slot));
    }

    internal void Created(ICard card)
    {
        if (For(card) is not null) return;
        Register(PhysicalId(card), new(null, "Created", _nextCreation++));
    }

    internal void Share(ICard physical, ICard standIn)
    {
        if (For(physical) is not { } key) return;
        Register(PhysicalId(standIn), key);
    }

    private void Register(Guid id, ReplayInstanceKey key)
    {
        if (_idsByKey is not null)
        {
            if (_keys.TryGetValue(id, out var previous)) _idsByKey[previous].Remove(id);
            if (!_idsByKey.TryGetValue(key, out var ids)) _idsByKey[key] = ids = [];
            ids.Add(id);
        }
        _keys[id] = key;
        _snapshot = null;
    }

    internal IEnumerable<Card> Resolve(Game game, ReplayInstanceKey key, int incarnation)
    {
        // Built only for a restore. Further creations and face substitutions update the same index.
        _idsByKey ??= _keys.GroupBy(pair => pair.Value)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Key).ToList());
        if (!_idsByKey.TryGetValue(key, out var ids)) return [];
        return ids.Select(id => game.TryGet(new ObjectRef(id, incarnation))).OfType<Card>().Distinct();
    }

    // A manifested permanent's ObjectRef belongs to its underlying card. The wrapper ID is a public mask.
    private static Guid PhysicalId(ICard card) => card is Card physical ? physical.Ref.CardId : card.InstanceId;
    internal ReplayInstanceKey? For(ICard card) => _keys.GetValueOrDefault(PhysicalId(card));
    internal IReadOnlyDictionary<Guid, ReplayInstanceKey> Snapshot() => (_snapshot ??= new(_keys)).AsReadOnly();
    internal void CopyFrom(ReplayInstances source)
    {
        foreach (var pair in source._keys) _keys.Add(pair.Key, pair.Value);
        foreach (var pair in source._slots) _slots.Add(pair.Key, pair.Value);
        _nextCreation = source._nextCreation;
    }
}
