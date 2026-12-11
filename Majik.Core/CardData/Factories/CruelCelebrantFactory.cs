using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Cruel Celebrant (War of the Spark, {W}{B}).
///
/// Creature — Vampire 1/2. Oracle text (Scryfall, verified):
///   "Whenever Cruel Celebrant or another creature or planeswalker you
///    control dies, each opponent loses 1 life and you gain 1 life."
///
/// ## Implemented (v1)
/// - 1/2 Creature — Vampire {W}{B}; owner / controller wired.
/// - <b>Aristocrat death trigger (CR 603.1 + CR 700.4)</b>: a single
///   <see cref="TriggeredAbility"/> fires on
///   <see cref="CardMovedEvent"/> with FromZone = Battlefield + ToZone =
///   Graveyard where the moved card is controlled by the Celebrant's
///   controller AND is either a <see cref="CardType.Creature"/> or a
///   <see cref="CardType.Planeswalker"/>. The wording "Cruel Celebrant or
///   another creature or planeswalker you control" collapses to "a
///   creature or planeswalker you control" because the Celebrant itself
///   is a creature you control — there is no third-trigger nuance. CR
///   603.10 — controller is read off the moved card (engine keeps
///   <see cref="Permanent.Controller"/> across the zone move, so the
///   LKI snapshot is effectively the live read; same shape as The
///   Meathook Massacre's dies-triggers).
/// - <b>Drain effect</b>: on resolution each opponent loses 1 life and
///   the controller gains 1 life. Opponents are enumerated via the
///   optional <paramref name="opponentResolver"/> (mirrors The Meathook
///   Massacre's resolver shape — single-arg <c>Create(owner)</c>
///   silently no-ops the opponent-drain side, the lifegain side always
///   fires).
///
/// ## Notes
/// - <b>Last-known-information for the dying permanent (CR 603.10)</b>:
///   the "a creature or planeswalker you control" branch reads the dying
///   object's controller from <see cref="CardMovedEvent.LkiController"/>
///   — the snapshot captured at the instant of death by
///   <see cref="Majik.Core.Services.ZoneService"/>, BEFORE the
///   battlefield-exit controller reset (CR 110.2). So a creature you
///   control via a control-change effect (Act of Treason / Threaten)
///   that dies correctly fires YOUR payoff, and one an opponent has
///   stolen from you does not.
///
/// ## Deferred (v1 gaps)
/// - <b>Lifelink semantics</b>: the printed text does NOT use lifelink
///   — the lifegain and lifeloss are separate effects on the same
///   trigger (CR 119.3 — each is a discrete life-change event). This
///   matters for lifegain-payoff triggers (Heliod, Sun-Crowned) and
///   life-loss-matters effects (Sanguine Bond / Vito).
/// </summary>
[CardName("Cruel Celebrant")]
public static class CruelCelebrantFactory
{
    public const string CardName = "Cruel Celebrant";
    public const string PrintedManaCost = "{W}{B}";
    public const int Power = 1;
    public const int Toughness = 2;
    public const int DrainAmount = 1;
    public const int GainAmount = 1;

    /// <summary>
    /// Construct Cruel Celebrant. The death-trigger drains 1 life from each
    /// opponent (read from the LIVE resolution context at resolution via
    /// <see cref="ContextOpponents"/>) and gains the controller 1 life. On the
    /// production routed build (which dispatches this single-arg overload and
    /// auto-binds the trigger via <see cref="TriggerManager.BindCard"/>) the
    /// drain is correct — it is no longer inert.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null);

    /// <summary>
    /// Construct Cruel Celebrant with optional runtime services.
    /// <paramref name="triggers"/> registers the triggered ability so the bus
    /// drives it automatically. "Each opponent" is always read from the live
    /// resolution context at resolution.
    /// </summary>
    public static Creature Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Vampire });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Death trigger — CR 603.1 + CR 700.4.
        //   "Whenever Cruel Celebrant or another creature or planeswalker
        //    you control dies, each opponent loses 1 life and you gain 1
        //    life."
        // The "or another" wording reads as a single trigger over the
        // union {self, your other creatures, your planeswalkers}. Since
        // the Celebrant itself is a creature-you-control, the union
        // collapses to "a creature or planeswalker you control" — one
        // predicate, one trigger.
        // ----------------------------------------------------------------
        var diesCondition = new EventTriggerCondition<CardMovedEvent>((e, ability) =>
        {
            if (e.FromZone != ZoneType.Battlefield) return false;
            if (e.ToZone != ZoneType.Graveyard) return false;
            if (!e.LkiHasType(CardType.Creature)
                && !e.LkiHasType(CardType.Planeswalker)) return false;
            // CR 603.10 — read the dying object's controller from last-known
            // information at the instant of death (e.LkiController), NOT off
            // the moved card. Once a permanent leaves the battlefield the
            // engine resets Controller back to the owner (CR 110.2), so the
            // live read is stale for a creature controlled via a control-change
            // effect (Act of Treason / Threaten).
            // "you" is its controller now (CR 603.2, 109.5); for its own death the one it had as it left (CR 603.10a).
            var you = ReferenceEquals(e.DepartedCard, abilitySource) ? e.LkiController ?? owner : Triggers.You(ability, owner);
            return ReferenceEquals(e.LkiController, you);
        });

        // "Each opponent" is read from the LIVE resolution context
        // (ctx.Game.AllPlayers, filtered to non-controller / not-lost) — NOT a
        // captured resolver, which was null on the routed prod build and made
        // the drain INERT in real games (mirrors Stormbreath #2540 / Yawgmoth +
        // Priest #2543 / Grist #2549). The lifegain side always fires.
        var drainEffect = new Effect(
            $"{CardName}: each opponent loses 1 life + controller gains 1 life",
            ctx =>
            {
                var controller = ctx.You(abilitySource); // CR 603.10a, 109.5: its controller as it died
                using (Fx.ChangeTogether(ctx))
                {
                    foreach (var opp in ContextOpponents.Of(ctx, controller))
                    {
                        Fx.LoseLife(opp, DrainAmount);
                    }
                }
                Fx.GainLife(controller, GainAmount);
                return ValueTask.CompletedTask;
            });

        var diesTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: diesCondition,
            effects: new IEffect[] { drainEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(diesTrigger);
        triggers?.RegisterTriggeredAbility(diesTrigger);

        return card;
    }
}
