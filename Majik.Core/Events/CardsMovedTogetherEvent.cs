namespace Majik.Core.Events;

/// <summary>
/// #5293 — several cards that moved at the same time (CR 704.3 state-based
/// actions, "destroy all", "exile all", players leaving the game): one event of
/// the rules, announced as one <see cref="CardMovedEvent"/> per card, each
/// carrying its own last known information (CR 603.10a) and this object.
/// </summary>
public sealed class SimultaneousMoves
{
    internal SimultaneousMoves(IReadOnlyList<CardMovedEvent> moves) => Moves = moves;

    /// <summary>Every move of the event, in the order they are announced.</summary>
    public IReadOnlyList<CardMovedEvent> Moves { get; }

    private Dictionary<object, CardMovedEvent>? _leaves;

    /// <summary>CR 603.10a — the move by which <paramref name="card"/> left the
    /// battlefield in this event; null when it did not. A leaves-the-battlefield
    /// ability of a card that left in it looks back at every move of it.</summary>
    internal CardMovedEvent? LeaveOf(object card)
    {
        if (_leaves is null)
        {
            _leaves = new Dictionary<object, CardMovedEvent>(ReferenceEqualityComparer.Instance);
            foreach (var move in Moves)
                if (move.FromZone == Zones.ZoneType.Battlefield && move.ToZone != Zones.ZoneType.Battlefield)
                    _leaves.TryAdd(move.Card, move);
        }
        return _leaves.GetValueOrDefault(card);
    }
}

/// <summary>
/// #5293 — published once after every <see cref="CardMovedEvent"/> of a
/// simultaneous move has been announced. Until then each leaves-the-battlefield
/// ability of a card that left looks back at every move of the event (CR
/// 603.10a); after it, what ended with the event ends ("for as long as", CR
/// 611.2b) and the abilities of the cards that left stop triggering.
/// </summary>
public sealed class CardsMovedTogetherEvent : GameEvent
{
    public CardsMovedTogetherEvent(SimultaneousMoves moves)
    {
        ArgumentNullException.ThrowIfNull(moves);
        Moves = moves;
    }

    public SimultaneousMoves Moves { get; }
}
