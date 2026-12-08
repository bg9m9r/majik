using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Reckless Impulse (Innistrad: Crimson Vow, {1}{R}).
///
/// Sorcery. Oracle text:
///   "Exile the top two cards of your library. Until the end of your
///    next turn, you may play those cards."
///
/// ## Implemented (v1)
/// - Sorcery shape, printed mana cost {1}{R}, MV 2.
/// - <b>Resolve</b> (via <see cref="BuildResolveEffect"/>): exile the top
///   two cards of the caster's library to the caster's exile zone (CR 701.20).
///   Then stamp a runtime exile-cast grant (<see cref="Card.GrantRuntimeExileCast"/>)
///   on each exiled card so the caster may cast them from exile via
///   <see cref="ExileCastAlternativeCost"/>. The granted cost is each
///   card's printed mana cost — "you may play those cards" with no
///   alternative cost rider (CR 118.9).
/// - <b>"Until the end of your next turn"</b> (CR 611.2a, 500.7): the shared
///   <see cref="ExilePlayPermission.ScheduleRevocation"/> ends it at the
///   cleanup of the caster's next turn, however many players there are.
///
/// ## Deferred (v1 gaps)
/// - <b>Empty-library mid-exile</b>: v1 stops exiling when the library
///   runs out (CR 701.20 does not impose an SBA flag for exile).
/// - A cast in a real game has no rules yet, and "play" does not cover lands:
///   #3789 and #3617. <see cref="UnsupportedSpells"/> refuses the card.
/// </summary>
[CardName("Reckless Impulse")]
public static class RecklessImpulseFactory
{
    public const string CardName = "Reckless Impulse";
    public const string PrintedManaCost = "{1}{R}";
    public const int CardsExiled = 2;

    /// <summary>
    /// Construct Reckless Impulse with no live event-bus wiring. The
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
    /// Build Reckless Impulse's resolve effect — exile top 2 cards of
    /// <paramref name="caster"/>'s library and stamp a runtime exile-cast
    /// grant on each so the caster may cast them from exile for their
    /// printed mana cost. When <paramref name="eventBus"/> is non-null,
    /// schedule the EOT cleanup on the caster's NEXT turn's Cleanup step
    /// (CR 514.2 — second cleanup belonging to the caster after the cast).
    /// </summary>
    public static IReadOnlyList<IEffect> BuildResolveEffect(
        Player caster,
        IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(caster);

        return new IEffect[]
        {
            Effect.WithContext(
                "Reckless Impulse: exile top 2 + may-cast-from-exile until end of your next turn",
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
                    // ExilePlayPermission scheduler: one shared revocation on
                    // the caster's SECOND Cleanup (the first is this turn's).
                    ExilePlayPermission.ScheduleRevocation(
                        caster, ExilePlayExpiry.EndOfYourNextTurn, ResolvingGame.EventBus(rc, eventBus),
                        () => { foreach (var s in stamped) s.ClearRuntimeExileCast(); });
                }),
        };
    }
}
