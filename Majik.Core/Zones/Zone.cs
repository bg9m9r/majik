using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Services;

namespace Majik.Core.Zones;

/// <summary>
/// Generic zone implementation.
/// Manages a collection of cards.
/// <para>
/// CR 403.1 — there is one battlefield. A player's battlefield list is the part
/// of it that player <b>controls</b> (CR 110.2), whoever owns the cards: a
/// change of control hands the permanent over (<see cref="HandOver"/>), and
/// removing a permanent through any player's list takes it off the
/// battlefield. Read "you control" from your own list; read "you own" from
/// every player's list by <see cref="ICard.Owner"/>.
/// </para>
/// <para>
/// #3882 / #3929 / #3933 — a player's graveyard, exile, battlefield and
/// library are the one funnel every move into them goes through. A move made through
/// <see cref="ZoneService"/> is already replaced and announced. Every other
/// way a card is put into one of them (a cost, a keyword, a binder or a card
/// definition that takes the card out of its zone and adds it here) is a move
/// the game has not seen: in a live game (a zone service is registered for
/// the zone's player) <see cref="AddCard"/> hands it to
/// <see cref="ZoneService.CommitDirectMove"/>, which consults the replacement
/// effects (CR 614), commits the move once (one zone change, CR 400.7) and
/// announces it once with its last-known controller (CR 603.6a, 603.10a).
/// A card already in a zone of this type (a control change, a reorder such as
/// a scry or "the rest on the bottom") is not moving and is added as it is. A
/// direct add keeps its position: <see cref="InsertCardAt"/> at the index
/// asked for (a library's top is index 0, CR 401.7), <see cref="AddCard"/> at
/// the end (a library's bottom).
/// </para>
/// <para>
/// The card's zone is where the list that holds it is: in a live game a
/// caller's own "its zone is now X" (<see cref="CardInternalExtensions.SetZone"/>)
/// for a funnelled zone neither moves the card nor counts as a zone change
/// (<see cref="Card.Zone"/>). Set before the add, the add makes the move; set
/// after a replacement sent the card elsewhere, it is ignored.
/// </para>
/// </summary>
public class Zone : IZone
{
    private readonly List<ICard> _cards = new();
    private readonly Player? _player;

    public ZoneType Type { get; }
    public string Name { get; }
    public int Count => _cards.Count;

    public Zone(ZoneType type, string name)
        : this(type, name, player: null)
    {
    }

    /// <summary>A zone of <paramref name="player"/>'s (their
    /// <see cref="ZoneManager"/>); the funnelled ones route direct adds
    /// through the live zone service.</summary>
    internal Zone(ZoneType type, string name, Player? player)
    {
        Type = type;
        Name = name;
        _player = player;
    }

    /// <summary>The player whose zone this is; null for a free-standing zone.
    /// A battlefield's player controls what enters it (CR 110.2).</summary>
    internal Player? Player => _player;

    /// <summary>#3929 / #3933 — the destinations whose direct adds are
    /// funnelled. A card already in a library that is put back into it (scry,
    /// surveil, "put the rest on the bottom", a shuffle) is not moving: it
    /// stays the same object (CR 400.7 applies to a change of zone only) and
    /// is placed as it is. Hand (#3932) follows.</summary>
    internal static bool IsFunnelled(ZoneType type) =>
        type is ZoneType.Graveyard or ZoneType.Exile or ZoneType.Battlefield or ZoneType.Library;

    /// <summary><see cref="IsFunnelled(ZoneType)"/> for this card. A back-face
    /// object exists only on the stack and the battlefield (CR 712.8a), so a
    /// direct add of one to a hand too is the zone service's move, which puts
    /// the double-faced card there instead.
    /// <para>CR 903.9b — so is a direct add of a commander to a hand, until
    /// every hand is funnelled (#3932): its owner may put it into the command
    /// zone instead, which only a move the zone service makes can offer. A
    /// draw, a bounce and a return from a graveyard are all asked this way.</para>
    /// </summary>
    internal static bool IsFunnelled(ZoneType type, Card card) =>
        IsFunnelled(type)
        || (type == ZoneType.Hand
            && (card.BackFaceOf is not null || card.Owner?.Game?.Commanders.IsCommander(card) == true));

    public void AddCard(ICard card)
    {
        if (card == null)
        {
            throw new ArgumentNullException(nameof(card));
        }

        if (card is Card { HasLeftTheGame: true }) return; // CR 800.4d
        if (OwnersZoneFor(card) is { } owners) { owners.AddCard(card); return; }
        if (!TryFunnel(card, index: null)) Place(card, index: null);
    }

    public bool RemoveCard(ICard card)
    {
        var index = _cards.IndexOf(card);
        var removed = index >= 0;
        if (removed)
        {
            _cards.RemoveAt(index);
            if (card is Card held && ReferenceEquals(held.HeldBy, this))
            {
                held.HeldBy = null;
                held.RemovedFrom = (this, index);
            }
        }
        // CR 403.1 — one battlefield: another player controls the permanent.
        if (!removed && Type == ZoneType.Battlefield && _player is not null
            && card is Card { HeldBy: Zone { Type: ZoneType.Battlefield } elsewhere } && !ReferenceEquals(elsewhere, this))
        {
            return elsewhere.RemoveCard(card);
        }
        return removed;
    }

    /// <summary>CR 400.3 — a permanent that would go to a library, hand,
    /// graveyard or exile list other than its owner's goes to its owner's: its
    /// controller's lists are not where it belongs. Null when this is the
    /// list to use.</summary>
    private IZone? OwnersZoneFor(ICard card) =>
        _player is not null
        && Type is ZoneType.Library or ZoneType.Hand or ZoneType.Graveyard or ZoneType.Exile
        && card is Card { Zone: ZoneType.Battlefield, Owner: { } owner }
        && !ReferenceEquals(owner, _player)
            ? owner.Zones.GetZone(Type)
            : null;

    /// <summary>CR 110.2 — move <paramref name="card"/> from this battlefield
    /// list to <paramref name="to"/>, its new controller's. Not a zone change:
    /// it is the same object (CR 400.7), so nothing else about it moves.</summary>
    internal void HandOver(Card card, Zone to)
    {
        if (ReferenceEquals(this, to) || !_cards.Remove(card)) return;
        to._cards.Add(card);
        card.HeldBy = to;
    }

    /// <summary>CR 732.1 — this list holds <paramref name="cards"/> again, in their order. Not a
    /// move: the caller restores the objects themselves.</summary>
    internal void HoldAgain(IReadOnlyList<ICard> cards)
    {
        foreach (var card in _cards)
            if (card is Card held && ReferenceEquals(held.HeldBy, this)) held.HeldBy = null;
        _cards.Clear();
        _cards.AddRange(cards);
        foreach (var card in cards)
        {
            if (card is not Card held) continue;
            held.HeldBy = this;
            held.RemovedFrom = null;
        }
    }

    public bool ContainsCard(ICard card)
    {
        return _cards.Contains(card);
    }

    public IEnumerable<ICard> GetCards()
    {
        return _cards.ToList();
    }

    /// <inheritdoc cref="IZone.CardsView"/>
    public IReadOnlyList<ICard> CardsView => _cards;

    public void Clear()
    {
        foreach (var card in _cards)
        {
            if (card is Card held && ReferenceEquals(held.HeldBy, this)) held.HeldBy = null;
        }
        _cards.Clear();
    }

    public void InsertCardAt(int index, ICard card)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (card is Card { HasLeftTheGame: true }) return; // CR 800.4d
        if (OwnersZoneFor(card) is { } owners) { owners.InsertCardAt(index, card); return; }
        if (!TryFunnel(card, index)) Place(card, index);
    }

    /// <summary>Put <paramref name="card"/> into this list (at
    /// <paramref name="index"/>, clamped, or on the end) and set its zone: the
    /// list operation itself. A zone-service commit places the card it moves
    /// here; everything else goes through <see cref="AddCard"/>.</summary>
    internal void Place(ICard card, int? index)
    {
        if (_cards.Contains(card)) return;
        if (index is { } at) _cards.Insert(Math.Clamp(at, 0, _cards.Count), card);
        else _cards.Add(card);
        if (card is Card held)
        {
            held.HeldBy = this;
            held.RemovedFrom = null;
        }
        card.SetZone(Type);
        if (Type == ZoneType.Battlefield) JoinTheGamesLayers(card);
    }

    /// <summary>
    /// #3973 / #4037 — CR 111.4, 613.1: a permanent on the battlefield is
    /// affected by continuous effects like any other, token or card. In a live
    /// game (a zone service is registered for this battlefield's player) every
    /// permanent that arrives here reads its characteristics through the game's
    /// layer system, so an effect registered on it ("until end of turn" pumps,
    /// -X/-X, "can't block", anthems) applies. A token made by any path, a
    /// copy, or a card a factory wired to another service all get the game's
    /// one service; nothing else needs to wire it.
    /// </summary>
    private void JoinTheGamesLayers(ICard card)
    {
        if (card is not Permanent permanent || _player is null) return;
        if (ZoneServiceRegistry.Get(_player) is null) return;
        if (Majik.Core.Effects.ContinuousEffectsServiceProvider.Get(_player) is { } layers
            && !ReferenceEquals(permanent.ActiveEffects, layers))
        {
            permanent.ActiveEffects = layers;
        }
    }

    /// <summary>Hand a direct add to the live zone service; false when it is
    /// not a move (the card is already in a zone of this type, or the zone
    /// service is committing it), the zone is not funnelled, or no game is
    /// live.</summary>
    private bool TryFunnel(ICard card, int? index)
    {
        if (_player is null || card is not Card moving || !IsFunnelled(Type, moving)) return false;
        if (moving.IsCommitting) return false;
        if (moving.Zone == Type || _cards.Contains(card)) return false;
        var zones = ZoneServiceRegistry.Get(_player);
        if (zones is null) return false;
        zones.CommitDirectMove(moving, moving.Zone, this, index);
        return true;
    }

    /// <summary>
    /// CR 701.20 — Fisher-Yates shuffle of the underlying card list in
    /// place. <paramref name="random"/> is required so deterministic
    /// replay is preserved (seeded RNG → identical sequence).
    ///
    /// We only shuffle when ordering is meaningful — Library is the
    /// canonical caller; Battlefield / Hand / Graveyard are spec'd to
    /// no-op on shuffle but the operation is still safe (it just
    /// re-orders an order-insensitive collection).
    /// </summary>
    public void Shuffle(GameRandom random)
    {
        if (random == null) throw new ArgumentNullException(nameof(random));
        if (_cards.Count < 2) return;
        random.Shuffle(_cards);
    }
}
