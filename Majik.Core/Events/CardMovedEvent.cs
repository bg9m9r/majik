using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Rules;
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

    internal DepartureVisibility VisibleBefore { get; }

    internal ICardObservation? Departure { get; init; }
    internal ICardObservation? Arrival { get; set; }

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
    public ObjectSnapshot? Departed { get => _departed; init => _departed = value; }
    private ObjectSnapshot? _departed;

    internal void CompleteDeparture()
    {
        if (DepartedCard is Card card && DepartingObject is { } ended)
            _departed = card.Memory?.Of(ended);
    }

    /// <summary>#5293 — set when this move was one of several made at the same
    /// time (CR 704.3, 603.10a): the event they share. Null for a move made
    /// alone.</summary>
    public SimultaneousMoves? Simultaneous { get; internal set; }

    /// <summary>Whether the move took a permanent off the battlefield.</summary>
    internal bool LeavesBattlefield => FromZone == ZoneType.Battlefield && ToZone != ZoneType.Battlefield;

    // CR 603.10a. The same occurrence is matched before the move and published after it.
    internal ObjectRef? DepartingObject { get; init; }
    internal PermanentSacrificedEvent? Sacrifice { get; set; }
    internal Abilities.TriggerManager? MatchedBy { get; set; }
    internal List<Abilities.TriggerMatch>? Matches { get; set; }

    // CR 603.7b, 400.2. Preserve hidden information when describing an occurrence.
    internal string OccurrenceLabel(Player chooser)
    {
        var publicDestination = ToZone is ZoneType.Graveyard or ZoneType.Battlefield or ZoneType.Stack or ZoneType.Command
            || ToZone == ZoneType.Exile && ArrivedCard is Card { IsExiledFaceDown: false };
        var ownHand = ReferenceEquals(ArrivedCard.Owner, chooser) && (FromZone == ZoneType.Hand || ToZone == ZoneType.Hand);
        var name = publicDestination ? ArrivedCard.Name :
            (VisibleBefore.Includes(chooser) || ownHand) && LeftFaceDown is null ? DepartedCard.Name : "Card";
        // The public destination's position distinguishes identically named cards.
        var destination = ToZone.ToString();
        if ((publicDestination || ownHand && ToZone == ZoneType.Hand) && ArrivedCard is Card { HeldBy: { } held })
        {
            var position = held.GetCards().TakeWhile(c => !ReferenceEquals(c, ArrivedCard)).Count() + 1;
            destination += $" #{position}";
        }
        return $"{name} ({(LkiController ?? DepartedCard.Owner)?.Name}, {FromZone} to {destination})";
    }

    /// <summary>CR 603.10a — the permanent as it last existed on the
    /// battlefield (counters, damage, status, attachments, power and
    /// toughness); null when the move was not a battlefield exit through the
    /// zone service. The card itself has none of this any more (CR 400.7), so a
    /// leaves / dies condition reads it here: "whenever equipped creature dies"
    /// finds its Equipment in <c>LastKnown.Attachments</c>.</summary>
    public PermanentState? LastKnown =>
        Departed is { Zone: ZoneType.Battlefield } && ToZone != ZoneType.Battlefield ? Departed.Status :
        LeavesBattlefield && DepartedCard is Permanent live && DepartingObject == live.Ref ? live.LiveState : null;

    /// <summary>CR 603.10a — for a move off the battlefield, the permanent that
    /// left (<see cref="Departed"/>; the card's last one for an event no zone
    /// service published). Null when the card has not left the battlefield.</summary>
    internal ObjectRef? ObjectThatLeft => Departed?.Ref ?? (LeavesBattlefield ? DepartingObject : null) ?? LatestPermanentOfCard?.Ref;

    private ObjectSnapshot? LatestPermanentOfCard =>
        Card is Card moved ? moved.Memory?.LatestPermanent(moved.Ref.CardId) : null;

    /// <summary>CR 603.10a — "whenever equipped / enchanted creature dies": was
    /// <paramref name="attachment"/> attached to the moved permanent as it left?
    /// By the time the move is announced the two are no longer linked.</summary>
    public bool LeftWithAttached(Permanent attachment) =>
        DepartedCard is Permanent live && DepartingObject == live.Ref
            ? ReferenceEquals(attachment.AttachedTo, live)
            : (LastKnown ?? LatestPermanentOfCard?.Status)?.Attachments.Contains(attachment)
                ?? ReferenceEquals(attachment.AttachedTo, DepartedCard);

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
        VisibleBefore = DepartureVisibility.Capture(card, fromZone, leftFaceDownExile);
        FromZone = fromZone;
        ToZone = toZone;
        LkiController = lkiController;
        LeftFaceDownExile = leftFaceDownExile;
    }
}

/// <summary>CR 708.5 / 406.3 — a face-down object that moved: its
/// <see cref="Card.FaceDownId"/> and the players who could look at it.</summary>
internal sealed record FaceDownDeparture(Guid Id, IReadOnlyList<Player> Lookers);

/// <summary>CR 603.10a. The players who could see the object just before the event.
/// Public zones expose even a face-down permanent as an object (CR 708.2).</summary>
internal readonly struct DepartureVisibility
{
    private readonly IReadOnlyList<Player>? _viewers;
    private readonly Player? _onlyViewer;
    internal bool Everyone { get; }
    internal IReadOnlyList<Player> Viewers => _viewers ?? (_onlyViewer is null ? [] : [_onlyViewer]);
    internal bool Includes(Player viewer) => _viewers?.Contains(viewer) ?? ReferenceEquals(viewer, _onlyViewer);

    private DepartureVisibility(IReadOnlyList<Player>? viewers, Player? onlyViewer, bool everyone)
        => (_viewers, _onlyViewer, Everyone) = (viewers, onlyViewer, everyone);

    internal static DepartureVisibility Capture(ICard card, ZoneType from, bool faceDownExile)
    {
        var owner = card.Owner;
        IReadOnlyList<Player> seats = owner?.Game?.Players ?? (owner is null ? [] : [owner]);
        var top = from == ZoneType.Library && owner is not null
            ? LibraryTopPlayPermissions.VisibilityOf(card, owner) : LibraryTopVisibility.Hidden;
        if (from is ZoneType.Battlefield or ZoneType.Stack or ZoneType.Graveyard or ZoneType.Command
            || from == ZoneType.Exile && !faceDownExile || top == LibraryTopVisibility.Public)
        {
            for (int i = 0; i < seats.Count; i++)
                if (seats[i].HasLost) return new(seats.Where(p => p.IsInGame).ToArray(), null, true);
            return new(seats, null, true);
        }
        var granted = from is ZoneType.Hand or ZoneType.Library && HiddenZoneReveals.HasGrants(card);
        if (!granted && !faceDownExile && from != ZoneType.Hand && top == LibraryTopVisibility.Hidden)
            return default;

        // Most hidden cards have a single viewer. Keep that seat directly and
        // allocate a collection only when a second player can see the object.
        Player? first = null;
        List<Player>? several = null;
        int playing = 0;
        for (int i = 0; i < seats.Count; i++)
        {
            var player = seats[i];
            if (player.HasLost) continue;
            playing++;
            bool visible = faceDownExile ? card is Card exiled && exiled.FaceDownExileLookers.Contains(player)
                : ReferenceEquals(player, owner) && (from == ZoneType.Hand || top == LibraryTopVisibility.Controller)
                    || granted && HiddenZoneReveals.GrantsSight(card, player);
            if (!visible) continue;
            if (first is null) first = player;
            else (several ??= [first]).Add(player);
        }
        int seen = several?.Count ?? (first is null ? 0 : 1);
        return new(several, first, seen > 0 && seen == playing);
    }
}
