using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Light Up the Stage (Ravnica Allegiance, {2}{R}).
///
/// Sorcery. Oracle text:
///   "Spectacle {R} (You may cast this spell for its spectacle cost rather
///    than its mana cost if an opponent lost life this turn.)
///    Exile the top two cards of your library. Until the end of your
///    next turn, you may play those cards."
///
/// ## Implemented (v1)
/// - Sorcery shape, printed mana cost {2}{R}.
/// - <b>Resolve</b> (via <see cref="BuildResolveEffect"/>): exile the top
///   two cards of the caster's library to the caster's exile zone (CR
///   701.20). Then stamp a runtime exile-cast grant
///   (<see cref="Card.GrantRuntimeExileCast"/>) on each exiled card so the
///   caster may cast them from exile via
///   <see cref="ExileCastAlternativeCost"/>. The granted cost is each
///   card's printed mana cost — "you may play those cards" with no
///   alternative cost rider (CR 118.9 / Ravnica Allegiance reminder text).
/// - <b>"Until the end of your next turn"</b> (CR 611.2a, 500.7): the shared
///   <see cref="ExilePlayPermission.ScheduleRevocation"/> ends it at the
///   cleanup of the caster's next turn, however many players there are.
/// - <b>Spectacle {R}</b> alternative cost (CR 702.118) is exposed via
///   <see cref="BuildSpectacleCost"/>, which routes through
///   <see cref="SpectacleBinder.TryBind"/> against the printed
///   <see cref="OracleText"/>. The returned
///   <see cref="SpectacleAlternativeCost"/> (or null when no opponent has
///   lost life this turn) is passed by callers to
///   <see cref="Majik.Core.Game.SpellCastFlow.CastAsync"/>; the existing
///   alt-cost path handles cost substitution. Going through the binder
///   keeps the named-factory and data-driven oracle paths in sync —
///   mirrors <see cref="FaithlessLootingFactory.BuildFlashbackCost"/>.
///
/// ## Deferred (v1 gaps)
/// - A cast in a real game has no rules yet, and "play" does not cover lands:
///   #3789 and #3617. <see cref="UnsupportedSpells"/> refuses the card.
/// </summary>
[CardName("Light Up the Stage")]
public static class LightUpTheStageFactory
{
    public const string CardName = "Light Up the Stage";
    public const string PrintedManaCost = "{2}{R}";
    public const int CardsExiled = 2;

    /// <summary>
    /// Oracle text used by <see cref="BuildSpectacleCost"/> to derive the
    /// spectacle cost via <see cref="SpectacleBinder.TryBind"/>. Kept on
    /// the factory so the production load path (Scryfall row → oracle text
    /// → binder) and the named-factory test path bind the same shape.
    /// </summary>
    public const string OracleText =
        "Spectacle {R} (You may cast this spell for its spectacle cost rather than its mana cost if an opponent lost life this turn.)\n"
        + "Exile the top two cards of your library. Until the end of your next turn, you may play those cards.";

    /// <summary>
    /// Construct Light Up the Stage with no live event-bus wiring. The
    /// runtime exile-cast grant set by <see cref="BuildResolveEffect"/>
    /// will be stamped on the exiled cards but will NOT be cleared
    /// automatically (no Cleanup subscription). Callers exercising the
    /// effect in tests must clear via <see cref="Card.ClearRuntimeExileCast"/>
    /// to model "until end of your next turn" by hand.
    /// </summary>
    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = new Sorcery(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build Light Up the Stage's resolve effect — exile top 2 cards of
    /// <paramref name="caster"/>'s library and stamp a runtime exile-cast
    /// grant on each so the caster may cast them from exile for their
    /// printed mana cost, until the end of the caster's next turn (CR 514.2).
    /// </summary>
    public static IReadOnlyList<IEffect> BuildResolveEffect(
        Player caster,
        IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(caster);

        return new IEffect[]
        {
            Effect.WithContext(
                "Light Up the Stage: exile top 2 + may-cast-from-exile until end of your next turn",
                rc =>
                {
                    var stamped = new List<Card>(CardsExiled);
                    for (var i = 0; i < CardsExiled; i++)
                    {
                        var top = caster.Zones.Library.GetCards().FirstOrDefault();
                        if (top == null) break; // library underflow — no SBA flag for exile

                        caster.Zones.Library.RemoveCard(top);
                        caster.Zones.Exile.AddCard(top);
                        top.SetZone(ZoneType.Exile);

                        if (top is Card concrete)
                        {
                            // CR 118.9 — grant matches ExileCastAlternativeCost.
                            // Cost = printed mana cost ("you may play those
                            // cards" with no alternate-cost rider). Stamp only
                            // (bus null) so one shared subscription expires the
                            // whole batch.
                            ExilePlayPermission.Grant(concrete, caster, concrete.ManaCostValue);
                            stamped.Add(concrete);
                        }
                    }

                    if (stamped.Count == 0) return;

                    // CR 514.2 — "until end of your next turn" via the reusable
                    // ExilePlayPermission scheduler: one shared revocation at
                    // the cleanup of the caster's next turn.
                    ExilePlayPermission.ScheduleRevocation(
                        caster, ExilePlayExpiry.EndOfYourNextTurn, ResolvingGame.EventBus(rc, eventBus),
                        () => { foreach (var s in stamped) s.ClearRuntimeExileCast(); });
                }),
        };
    }

    /// <summary>
    /// Build the Spectacle {R} alternative cost (CR 702.118) by routing
    /// <see cref="OracleText"/> through <see cref="SpectacleBinder.TryBind"/>.
    /// Returns <c>null</c> when no opponent has lost life this turn — the
    /// caller falls back to the printed mana cost. Going through the
    /// binder keeps named-factory and data-driven oracle paths in sync
    /// — mirrors <see cref="FaithlessLootingFactory.BuildFlashbackCost"/>.
    /// </summary>
    public static SpectacleAlternativeCost? BuildSpectacleCost(
        Player caster,
        IReadOnlyList<Player> allPlayers)
    {
        return SpectacleBinder.TryBind(OracleText, caster, allPlayers);
    }
}
