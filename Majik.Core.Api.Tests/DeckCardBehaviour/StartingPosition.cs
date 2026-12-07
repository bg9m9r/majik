using System.Runtime.CompilerServices;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// The one way a real-game test harness puts a card into a starting position
/// (<see cref="LiveTable"/> and the deck-coverage probe). A placed card is the
/// card as it would be had it entered on an earlier turn, so it must be
/// indistinguishable from a card that entered for everything that outlasts
/// the entry (#3887):
/// <list type="bullet">
///   <item>its zone and zone-change count, and what it registers while on the
///   battlefield (static and continuous effects, replacement effects:
///   <c>Card.Zone</c>'s setter runs the battlefield registrations, CR 611.3a);</item>
///   <item>its controller, set before that runs, so the registrations read it;</item>
///   <item>its triggered abilities, registered for the zone it is in. The
///   trigger manager binds a card when it sees a <c>CardMovedEvent</c>, which
///   a placement does not publish, so this binds it directly (CR 603.6a);</item>
///   <item>its battlefield timestamp (CR 613.7d; the legend rule's order),
///   from the game's own logical clock, so it is older than anything that
///   enters in the game: the harness starts the game with
///   <see cref="ClockFor"/> (#3909);</item>
///   <item>no summoning sickness: it has been under its controller's control
///   since the start of their most recent turn (CR 302.6).</item>
/// </list>
/// What a placement deliberately does not do, because it belongs to the entry
/// itself and not to the permanent afterwards: publish a move event (so no
/// enters-the-battlefield trigger fires and no "entered this turn" tally
/// counts it), apply enters-the-battlefield replacements (enters tapped, enters
/// with counters, "as enters" choices, CR 614.1c-e), or attach an Aura or
/// Equipment. A test that needs those casts or puts the card onto the
/// battlefield in the game.
/// </summary>
internal static class StartingPosition
{
    private static readonly ConditionalWeakTable<GameFacade, LogicalClock> Clocks = new();

    /// <summary>The logical clock this facade's placements are stamped with.
    /// The game must run on it (<c>StartFullGameAsync(logicalClock: ...)</c>):
    /// before the game starts there is no game clock, and the process-wide
    /// fallback would stamp a placed permanent later than everything that
    /// enters in the game.</summary>
    public static ILogicalClock ClockFor(GameFacade facade) => Clocks.GetValue(facade, _ => new LogicalClock());

    public static ICard Put(GameFacade facade, Player p, ICard card, ZoneType to)
    {
        using var clock = LogicalClockScope.Push(ClockFor(facade));
        // A permanent placed before the game runs registers its static restrictions outside the game's
        // scope, i.e. in the process-wide fallback store, where they would outlive this table and stop
        // other tests' abilities (Karn, Cursed Totem: CR 605.1a). They go to a store nothing reads.
        using var restrictions = Majik.Core.Rules.ActivatedAbilityRestrictions.PushScope();
        if (to == ZoneType.Battlefield) card.SetController(p);
        // Placed, not moved: in a live game a plain add would be a move the
        // zone service replaces and announces (#3929, Zones.Zone). A placement
        // is the zone list operation alone, as part of no move.
        var placed = (Card)card;
        placed.BeginCommit();
        try { ((Zone)p.Zones.GetZone(to)).Place(card, index: null); }
        finally { placed.EndCommit(); }
        if (to == ZoneType.Battlefield && card is Permanent permanent)
        {
            permanent.MarkEnteredBattlefield();
            // It starts with its printed loyalty (CR 306.5b), as one put there before the game.
            Majik.Core.Services.EntryCounters.PlaceOnSetUpBoard(permanent);
            // A permanent that arrives during a game joins its layers as the zone places it (CR 613,
            // Zone.JoinTheGamesLayers); a starting position is placed before the game's scope exists.
            permanent.ActiveEffects ??= facade.ContinuousEffects;
            if (permanent is Creature creature) creature.ClearSummoningSickness();
            else permanent.HasSummoningSickness = false;
        }
        facade.Triggers.BindCard(card);
        return card;
    }
}
