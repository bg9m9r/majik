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

    internal void Setup(Game game, Player owner, ICard card, string collection)
    {
        if (_keys.ContainsKey(card.InstanceId)) return;
        var seat = Enumerable.Range(0, game.PlayersAsSetUp.Count).First(i => game.PlayersAsSetUp[i] == owner);
        var group = (seat, collection);
        var slot = _slots.GetValueOrDefault(group);
        _slots[group] = slot + 1;
        _keys.Add(card.InstanceId, new(seat, collection, slot));
        _snapshot = null;
    }

    internal void Created(ICard card)
    {
        if (_keys.ContainsKey(card.InstanceId)) return;
        _keys.Add(card.InstanceId, new(null, "Created", _nextCreation++));
        _snapshot = null;
    }

    internal void Share(ICard physical, ICard standIn)
    {
        if (For(physical) is not { } key) return;
        _keys[standIn.InstanceId] = key;
        _snapshot = null;
    }

    internal ReplayInstanceKey? For(ICard card) => _keys.GetValueOrDefault(card.InstanceId);
    internal IReadOnlyDictionary<Guid, ReplayInstanceKey> Snapshot() => (_snapshot ??= new(_keys)).AsReadOnly();
    internal void CopyFrom(ReplayInstances source)
    {
        foreach (var pair in source._keys) _keys.Add(pair.Key, pair.Value);
        foreach (var pair in source._slots) _slots.Add(pair.Key, pair.Value);
        _nextCreation = source._nextCreation;
    }
}
