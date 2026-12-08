using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// CR 400.7 — one object, as something that outlives a resolution refers to
/// it: a continuous effect's affected object, a delayed triggered ability's
/// "it", what a permanent is attached to. It names the object by its
/// <see cref="ObjectRef"/> and gives the card only while the card is still
/// that object (<see cref="Current"/>); once the card has changed zones it is a
/// new object and this gives nothing, never the new one.
/// <para>The one tracking rule. Nothing that holds one of these decides for
/// itself whether a zone change ended what it refers to: it asks
/// <see cref="Current"/>, <see cref="Is"/> or <see cref="IsGone"/>. The rule is
/// <see cref="Game.Game.TryGet(ObjectRef)"/>'s, without the search: an object
/// is the same object exactly while its card's <see cref="Card.Ref"/> is the
/// one taken. A card that leaves the game leaves its zone, so it ends its
/// object like any other move.</para>
/// <para>The exceptions the rules make are named, never a default:
/// <see cref="NextOnTheBattlefield"/> (CR 400.7a, 611.2: an effect created for
/// a permanent spell, or for a card as it is put onto the battlefield, applies
/// to the permanent it becomes).</para>
/// </summary>
public sealed class TrackedObject
{
    private readonly Card _card;
    private ObjectRef _object;
    // CR 400.7a — waiting for the card to arrive on the battlefield; _object is
    // then the object it was when this was taken.
    private bool _awaitsTheBattlefield;

    private TrackedObject(Card card, bool awaitsTheBattlefield)
    {
        _card = card;
        _object = card.Ref;
        _awaitsTheBattlefield = awaitsTheBattlefield;
    }

    /// <summary>The object <paramref name="card"/> is now. Null for no card.</summary>
    public static TrackedObject? Of(ICard? card) =>
        card is Card c ? new TrackedObject(c, awaitsTheBattlefield: false) : null;

    /// <summary>
    /// CR 400.7a / 611.2 — the permanent <paramref name="card"/> becomes when
    /// its next zone change puts it onto the battlefield, passing through the
    /// stack if it is being cast; nothing if it goes anywhere else first
    /// (countered, exiled). A card already on the battlefield is that object.
    /// </summary>
    public static TrackedObject? NextOnTheBattlefield(ICard? card) =>
        card is Card c ? new TrackedObject(c, awaitsTheBattlefield: c.Zone != ZoneType.Battlefield) : null;

    /// <summary>The object named. For one still awaited on the battlefield, the
    /// object the card was when this was taken.</summary>
    public ObjectRef Ref
    {
        get
        {
            Observe();
            return _object;
        }
    }

    /// <summary>The card, while it is still the object named; null once it has
    /// changed zones, and while an awaited permanent has not arrived.</summary>
    public Card? Current
    {
        get
        {
            Observe();
            return !_awaitsTheBattlefield && _card.Ref == _object ? _card : null;
        }
    }

    /// <summary>The object named is gone for good: its card has changed zones
    /// (or, for an awaited permanent, went somewhere other than the stack or the
    /// battlefield). False while an awaited permanent may still arrive.</summary>
    public bool IsGone
    {
        get
        {
            Observe();
            if (_card.Ref == _object) return false;
            return !_awaitsTheBattlefield || _card.Zone != ZoneType.Stack;
        }
    }

    /// <summary><paramref name="card"/> is the object named, and still is.</summary>
    public bool Is(ICard? card) => card is not null && ReferenceEquals(Current, card);

    /// <summary>The card of the object named, whether or not it is still that
    /// object: for the record of an object that has ended (its last known
    /// information, CR 608.2h) and for a copy of the game. Never a way to act on
    /// the object.</summary>
    internal Card Card => _card;

    /// <summary>Name the object the card is now instead: for the one rule that
    /// carries a link across a zone change (CR 303.4a, a resolving Aura and
    /// what it enchants).</summary>
    internal TrackedObject Renewed() => new(_card, awaitsTheBattlefield: false);

    /// <summary>Name the object the card is at this moment: a holder that is
    /// built first and registered later refers to the object as it is
    /// registered (<see cref="Effects.ContinuousEffectsService.Register"/>).</summary>
    internal void TakeNow() => _object = _card.Ref;

    /// <summary>This reference in a simulated copy of the game, whose card for
    /// this one's is <paramref name="copyOf"/>'s: the copy's card is the same
    /// object there (<see cref="ObjectRef"/> survives the copy).</summary>
    internal TrackedObject CopyFor(Func<Card, Card> copyOf)
    {
        Observe();
        return new TrackedObject(copyOf(_card), _awaitsTheBattlefield) { _object = _object };
    }

    // An awaited permanent is locked onto the first time the card is seen on
    // the battlefield after a zone change.
    private void Observe()
    {
        if (!_awaitsTheBattlefield || _card.Ref == _object || _card.Zone != ZoneType.Battlefield) return;
        _object = _card.Ref;
        _awaitsTheBattlefield = false;
    }
}
