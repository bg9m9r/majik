using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 118.9 / CR 514.2 — the duration after which a temporary "you may
/// play/cast this exiled card" permission expires and the engine revokes it.
///
/// <para>
/// A grant stamped by an impulse-draw family effect (Reckless Impulse, Light
/// Up the Stage, March of Reckless Joy, Harnfel's "you may play those cards
/// this turn", Ragavan, …) is a TEMPORARY play permission bounded by a
/// duration. The engine must REVOKE the cast/play authorization when that
/// window closes rather than let the per-card
/// <see cref="Card.RuntimeExileCastAllowedCaster"/> stamp linger past its
/// duration — otherwise a card exiled "until end of turn" stays castable on
/// later turns.
/// </para>
/// </summary>
public enum ExilePlayExpiry
{
    /// <summary>
    /// "Until end of turn" / "this turn" (CR 514.2) — the grant clears at the
    /// FIRST Cleanup step belonging to the granted caster after it is stamped.
    /// Harnfel ("you may play those cards this turn"), Ragavan, Light Up the
    /// Stage's reminder corner, any "this turn"-scoped impulse.
    /// </summary>
    EndOfTurn,

    /// <summary>
    /// "Until the end of your next turn" (CR 514.2) — the grant clears at the
    /// SECOND Cleanup step belonging to the granted caster after it is stamped.
    /// A sorcery-speed impulse cast on the caster's own turn (Reckless Impulse,
    /// Light Up the Stage, March of Reckless Joy) resolves during the caster's
    /// turn, so the first such Cleanup is THIS turn's (grant survives) and the
    /// second is the caster's NEXT turn's (grant clears).
    /// </summary>
    EndOfYourNextTurn,
}

/// <summary>
/// CR 118.9 — reusable "exile this card and grant a TEMPORARY play/cast
/// permission with an expiry moment" primitive.
///
/// <para>
/// Generalizes the EOT-expiry bookkeeping that was previously copy-pasted
/// inline into every impulse-draw factory (Reckless Impulse, Light Up the
/// Stage, March of Reckless Joy, …): each stamped the per-card runtime grant
/// (<see cref="Card.GrantRuntimeExileCast"/>) and then duplicated a
/// <see cref="StepStartedEvent"/> subscription that counted Cleanup steps
/// belonging to the caster to know WHEN to revoke. The counting was identical
/// in every factory and exactly the residual the "temporary-play-this-card
/// permission-expiry" deferral named: a granted play permission bounded by a
/// duration so the engine revokes the authorization when the window closes.
/// </para>
///
/// <para>
/// This helper centralizes the stamp + the expiry into a single declarative
/// call. <see cref="GrantUntil"/> stamps the runtime grant on the exiled card
/// and — when a live <see cref="IEventBus"/> is supplied — schedules its
/// revocation at the declared <see cref="ExilePlayExpiry"/> moment by counting
/// Cleanup steps owned by the granted caster (CR 514.2). Without a bus the
/// grant persists until the caller clears it (the test path), exactly matching
/// the pre-existing per-factory behaviour.
/// </para>
///
/// <para>
/// The cast/play path itself is unchanged: <see cref="Costs.ExileCastAlternativeCost"/>
/// reads the same per-card stamp this helper writes, and
/// <see cref="Majik.Core.Game.SpellCastFlow"/> already routes a card from the
/// Exile zone onto the stack under that alt-cost — so the registry consult the
/// engine already does as a cast source is reused verbatim. The only thing
/// this primitive adds is the centralized, declarative EXPIRY of that
/// permission.
/// </para>
/// </summary>
public static class ExilePlayPermission
{
    /// <summary>
    /// Stamp a temporary play/cast permission on <paramref name="exiledCard"/>
    /// for <paramref name="caster"/> at <paramref name="cost"/>, and — when
    /// <paramref name="eventBus"/> is non-null — schedule its revocation at the
    /// <paramref name="expiry"/> moment (CR 118.9 / 514.2).
    ///
    /// <para>
    /// The grant is the per-card runtime stamp
    /// (<see cref="Card.GrantRuntimeExileCast"/>) that
    /// <see cref="Costs.ExileCastAlternativeCost"/> consults — so the card
    /// becomes a legal cast source from exile for exactly <paramref name="caster"/>
    /// until the window closes. <paramref name="spendAsAnyColor"/> (CR 609.4b)
    /// optionally relaxes the cost's coloured pips (Robber of the Rich-style).
    /// </para>
    ///
    /// <para>
    /// Returns the <see cref="Action"/> the scheduled handler runs to revoke
    /// the grant (it clears the per-card stamp). Callers that want to revoke
    /// early — or that have no bus — may invoke or store it; with a bus it also
    /// fires automatically at the expiry moment and unsubscribes.
    /// </para>
    /// </summary>
    public static Action GrantUntil(
        Card exiledCard,
        Player caster,
        ManaCost cost,
        ExilePlayExpiry expiry,
        IEventBus? eventBus = null,
        bool spendAsAnyColor = false)
    {
        var revoke = Grant(exiledCard, caster, cost, spendAsAnyColor);
        ScheduleRevocation(caster, expiry, eventBus, revoke);
        return revoke;
    }

    /// <summary>
    /// Stamp the permission only, with no expiry, and return the action that
    /// revokes it. For callers that stamp several cards under one duration
    /// and schedule a single shared <see cref="ScheduleRevocation"/> for all
    /// of them (Reckless Impulse, Light Up the Stage, Birgi, Hugs).
    /// </summary>
    public static Action Grant(
        Card exiledCard,
        Player caster,
        ManaCost cost,
        bool spendAsAnyColor = false)
    {
        ArgumentNullException.ThrowIfNull(exiledCard);
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(cost);

        // CR 305.2 / 601.1 — "you may play those cards this turn" is a PLAY
        // permission, and a land is PLAYED, not cast. A spell-CAST grant
        // (ExileCastAlternativeCost) never makes a LAND playable from exile,
        // so when the exiled card is a land we additionally stamp the land-play
        // half of the permission. The cast grant is still stamped (harmless on
        // a land — it is never a legal cast source), keeping the call shape
        // uniform; the land-play grant is the one the land-play path consults.
        exiledCard.GrantRuntimeExileCast(caster, cost, spendAsAnyColor);
        var isLand = CurrentTypes.HasType(exiledCard, Cards.Types.CardType.Land);
        if (isLand) exiledCard.GrantRuntimeExileLandPlay(caster);

        void Revoke()
        {
            exiledCard.ClearRuntimeExileCast();
            if (isLand) exiledCard.ClearRuntimeExileLandPlay();
        }

        return Revoke;
    }

    /// <summary>
    /// Schedule a single <paramref name="revoke"/> callback to run at the
    /// <paramref name="expiry"/> moment for <paramref name="caster"/>
    /// (CR 514.2). Call it when the grant is stamped (at resolution), not when
    /// the card is built: the bus is <paramref name="eventBus"/> when one was
    /// captured, else the live game's bus for <paramref name="caster"/>
    /// (<see cref="LiveBus"/>). With neither, the fault is reported through
    /// <see cref="Game.EngineDiagnostics"/> and the grant is left for the
    /// caller to clear.
    ///
    /// <para>
    /// Exposed for callers (e.g. Harnfel) that stamp several exiled cards under
    /// ONE duration and want a single shared subscription revoking all of them
    /// at once, rather than one subscription per card. The
    /// <paramref name="revoke"/> closure should clear every grant the caller
    /// stamped under this window.
    /// </para>
    ///
    /// <para>
    /// CR 514.2: "until end of turn" ends at the cleanup step of the CURRENT
    /// turn, whoever's turn it is. "Until the end of your next turn" ends at
    /// the cleanup step of the caster's next turn: the first cleanup the
    /// caster owns that belongs to a turn begun after the grant. A grant made
    /// during an opponent's turn therefore ends at the caster's very next turn.
    /// </para>
    /// </summary>
    public static void ScheduleRevocation(
        Player caster,
        ExilePlayExpiry expiry,
        IEventBus? eventBus,
        Action revoke)
    {
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(revoke);
        var bus = LiveBus(eventBus, caster, $"{expiry} exile-play permission");
        if (bus == null) return;

        var laterTurnBegan = false;
        Action<TurnStartedEvent>? onTurn = null;
        Action<StepStartedEvent>? onStep = null;
        onTurn = _ => laterTurnBegan = true;
        onStep = e =>
        {
            if (e.StepType != StepStateType.Cleanup) return;
            if (expiry == ExilePlayExpiry.EndOfYourNextTurn
                && (!laterTurnBegan || !ReferenceEquals(e.Player, caster))) return;

            revoke();
            bus.Unsubscribe(onStep!);
            bus.Unsubscribe(onTurn!);
        };
        bus.Subscribe(onTurn);
        bus.Subscribe(onStep);
    }

    /// <summary>
    /// The bus a duration that starts now should be scheduled on:
    /// <paramref name="captured"/> when the card was built with one, else the
    /// live game's bus for <paramref name="player"/>
    /// (<see cref="EventBusRegistry.Get"/>, registered at game start). A card
    /// built by the card-name dispatcher has no captured bus (#3613), so
    /// callers must resolve it when the effect resolves, not at construction.
    /// With no bus at all (no game is running) the missing expiry is reported
    /// through <see cref="Game.EngineDiagnostics"/>, never silently skipped,
    /// and <see langword="null"/> is returned.
    /// </summary>
    public static IEventBus? LiveBus(IEventBus? captured, Player player, string what)
    {
        var bus = captured ?? EventBusRegistry.Get(player);
        if (bus == null)
        {
            Game.EngineDiagnostics.Report(
                new InvalidOperationException($"{what}: no event bus to schedule its expiry on (CR 514.2); the permission will not end."),
                "ExilePlayPermission");
        }
        return bus;
    }

    /// <summary>
    /// CR 305.2 — the cards in exile that carry a runtime land-play grant
    /// (<see cref="Card.RuntimeExileLandPlayAllowedPlayer"/>) nominating
    /// <paramref name="player"/> and are lands — i.e. lands the player may
    /// PLAY from exile this turn (Harnfel, Horn of Bounty). The land-drop
    /// enumeration consults this so an exiled land surfaces as a legal land
    /// drop, parallel to
    /// <see cref="Rules.LibraryTopPlayPermissions.PlayableLandFromTop"/> on the
    /// library-top side. Playing one still consumes the normal land drop
    /// (enforced by <see cref="Game.LandDropTracker"/>); this is only the
    /// zone-source-legality surface. The permission names a player, not a
    /// zone: <paramref name="exiles"/> are the players whose exile is read
    /// (the player's own when not given).
    /// </summary>
    public static IEnumerable<Card> PlayableLandsFromExile(Player player, IEnumerable<Player>? exiles = null)
    {
        if (player == null) yield break;
        foreach (var c in (exiles ?? new[] { player }).SelectMany(p => p.Zones.Exile.GetCards()))
        {
            if (c is Card concrete
                && ReferenceEquals(concrete.RuntimeExileLandPlayAllowedPlayer, player)
                && CurrentTypes.HasType(concrete, Cards.Types.CardType.Land))
            {
                yield return concrete;
            }
        }
    }
}
