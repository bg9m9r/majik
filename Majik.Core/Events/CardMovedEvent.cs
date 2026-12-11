using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Events;

/// <summary>
/// Event fired when a card moves between zones.
/// </summary>
public class CardMovedEvent : GameEvent
{
    // CR 107.3m — available to triggers that see this entry.
    internal int? CastX { get; init; }

    /// <summary>
    /// The card that was moved.
    /// </summary>
    public ICard Card { get; }

    internal ICardObservation? Departure { get; init; }
    // Rule 603.10a. Includes a surviving permanent whose grant ended when another permanent left.
    internal Abilities.ITriggeredAbility[]? GrantsBefore { get; init; }
    internal ICardObservation? Arrival { get; init; }

    /// <summary>
    /// The zone the card moved from.
    /// </summary>
    public ZoneType FromZone { get; }

    /// <summary>
    /// The zone the card moved to.
    /// </summary>
    public ZoneType ToZone { get; }

    /// <summary>
    /// Last-known-information controller of the moved object — the player who
    /// controlled the card at the instant of the move, captured BEFORE any
    /// controller reset the zone change performs.
    ///
    /// CR 603.10 — leaves-the-battlefield / dies abilities, and any trigger
    /// that branches on "a creature you control" vs "a creature an opponent
    /// controls", must read the dying object's controller from last-known
    /// information at the moment it left the battlefield, NOT off the live
    /// card. Once a permanent moves Battlefield → Graveyard the engine resets
    /// <see cref="ICard.Controller"/> back to the owner (CR 110.2 — a card not
    /// on the battlefield/stack is controlled by its owner), so the live
    /// <see cref="ICard.Controller"/> is stale for these triggers. This
    /// snapshot preserves the correct controller.
    ///
    /// For battlefield exits via the production <c>ZoneService</c> path this is
    /// the controller as of immediately before the move. For direct
    /// construction (shape / dispatcher tests) it defaults to the card's
    /// current <see cref="ICard.Controller"/>, which is the correct LKI when no
    /// reset has happened yet.
    /// </summary>
    public Player? LkiController { get; }

    /// <summary>CR 406.3 — the card was in exile face down when it moved
    /// (the flag is already cleared on the card: it is face up in its new
    /// zone, CR 400.7). A move into a hidden zone (Bomat Courier returning its
    /// cards to hand) must not reveal it to players who could not look.</summary>
    public bool LeftFaceDownExile { get; }

    /// <summary>CR 708.9 / 406.3 — set when the object that moved was face down
    /// (the card is <see cref="Card"/>, whose state is already the new
    /// object's): the id it was known by and who could look at it. A player who
    /// could not still knows it by that id only.</summary>
    internal FaceDownDeparture? LeftFaceDown { get; init; }

    /// <summary>CR 708.9 / 712.8a — set when an object standing in for a card
    /// left: a face-down permanent leaving the battlefield, or a back-face
    /// spell or permanent leaving for another zone. The card it stood for,
    /// which is what is now in <see cref="ToZone"/>, face up.
    /// <see cref="Card"/> stays the object that left (last known information,
    /// CR 603.10: "a creature died"). Read <see cref="ArrivedCard"/> for "the
    /// card that is there now".</summary>
    public ICard? RevealedCard { get; init; }

    /// <summary>The card now in <see cref="ToZone"/>: <see cref="RevealedCard"/>
    /// when what left stood for a card, otherwise <see cref="Card"/>. What a
    /// "put into a graveyard from anywhere" trigger looks at and what "return
    /// that card" returns (CR 400.7e, 603.6c, 708.9, 712.8a).</summary>
    public ICard ArrivedCard => RevealedCard ?? Card;

    /// <summary><see cref="Card"/>, named for code that also asks where it
    /// went: the object that left, which "dies" and "leaves the battlefield"
    /// abilities look back at (CR 603.10a).</summary>
    public ICard DepartedCard => Card;

    /// <summary>CR 603.10a / 608.2h — the card's types as it last existed on the
    /// battlefield, captured before the move; null when the card did not leave
    /// the battlefield through the zone service. A card's types after the move are
    /// those of its new zone (Grist, the Hunger Tide is a creature card in the
    /// graveyard but was only a planeswalker on the battlefield).</summary>
    public IReadOnlyList<CardType>? LkiCardTypes { get; init; }

    /// <summary>Subtype companion to <see cref="LkiCardTypes"/>.</summary>
    public IReadOnlyList<CardSubtype>? LkiSubtypes { get; init; }

    /// <summary>CR 603.10a / 608.2h — the object this move ended, as it last
    /// existed on the battlefield or the stack: the record
    /// <see cref="Majik.Core.Game.Game.LastKnown"/> gives for its ref. Null when
    /// the move left neither through the zone service.</summary>
    public ObjectSnapshot? Departed { get; init; }

    /// <summary>CR 603.10a — the permanent as it last existed on the
    /// battlefield (counters, damage, status, attachments, power and
    /// toughness); null when the move was not a battlefield exit through the
    /// zone service. The card itself has none of this any more (CR 400.7), so a
    /// leaves / dies condition reads it here: "whenever equipped creature dies"
    /// finds its Equipment in <c>LastKnown.Attachments</c>.</summary>
    /// <summary>#5293 — set when this move was one of several made at the same
    /// time (CR 704.3, 603.10a): the event they share. Null for a move made
    /// alone.</summary>
    public SimultaneousMoves? Simultaneous { get; internal set; }

    /// <summary>CR 603.10a — a move whose abilities look back in time: a
    /// permanent leaving the battlefield. (A sacrifice is one too, by its own
    /// event.) The other moves that look back (leaving a graveyard, a visible
    /// object put into a hand or a library) are not built: which of them a
    /// trigger sees depends on what it watches (#5364).</summary>
    internal bool LooksBack => FromZone == ZoneType.Battlefield && ToZone != ZoneType.Battlefield;

    public PermanentState? LastKnown =>
        Departed is { Zone: ZoneType.Battlefield } && ToZone != ZoneType.Battlefield ? Departed.Status : null;

    /// <summary>CR 603.10a — for a move off the battlefield, the permanent that
    /// left (<see cref="Departed"/>; the card's last one for an event no zone
    /// service published). Null when the card has not left the battlefield.</summary>
    internal ObjectRef? ObjectThatLeft => Departed?.Ref ?? LatestPermanentOfCard?.Ref;

    private ObjectSnapshot? LatestPermanentOfCard =>
        Card is Card moved ? moved.Memory?.LatestPermanent(moved.Ref.CardId) : null;

    /// <summary>CR 603.10a — "whenever equipped / enchanted creature dies": was
    /// <paramref name="attachment"/> attached to the moved permanent as it left?
    /// By the time the move is announced the two are no longer linked.</summary>
    public bool LeftWithAttached(Permanent attachment) =>
        (LastKnown ?? LatestPermanentOfCard?.Status)?.Attachments.Contains(attachment)
        ?? ReferenceEquals(attachment.AttachedTo, Card);

    /// <summary>"Dies" and leaves-the-battlefield abilities (CR 603.6c, 700.4):
    /// was the object this type when it left the battlefield? Anything else, and a
    /// "from anywhere" trigger (CR 603.6c), reads <see cref="ArrivedCard"/> in its new zone.</summary>
    public bool LkiHasType(CardType type) => LkiCardTypes?.Contains(type) ?? Card.HasType(type);

    /// <summary>Subtype companion to <see cref="LkiHasType"/>.</summary>
    public bool LkiHasSubtype(CardSubtype subtype) => LkiSubtypes?.Contains(subtype) ?? Card.HasSubtype(subtype);

    public CardMovedEvent(ICard card, ZoneType fromZone, ZoneType toZone)
        : this(card, fromZone, toZone, card.Controller)
    {
    }

    public CardMovedEvent(ICard card, ZoneType fromZone, ZoneType toZone, Player? lkiController)
        : this(card, fromZone, toZone, lkiController, leftFaceDownExile: false)
    {
    }

    public CardMovedEvent(ICard card, ZoneType fromZone, ZoneType toZone, Player? lkiController, bool leftFaceDownExile)
        : base()
    {
        Card = card;
        FromZone = fromZone;
        ToZone = toZone;
        LkiController = lkiController;
        LeftFaceDownExile = leftFaceDownExile;
    }
}

/// <summary>CR 708.5 / 406.3 — a face-down object that moved: its
/// <see cref="Card.FaceDownId"/> and the players who could look at it.</summary>
internal sealed record FaceDownDeparture(Guid Id, IReadOnlyList<Player> Lookers);
