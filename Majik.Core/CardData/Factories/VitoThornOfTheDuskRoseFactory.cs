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
/// Named-card factory for Vito, Thorn of the Dusk Rose (Core Set 2021,
/// {1}{B}{B}).
///
/// Legendary Creature — Vampire Cleric 1/3. Oracle text:
///   "Lifelink
///    Whenever you gain life, each opponent loses that much life."
///
/// ## Implemented (v1)
/// - 1/3 Legendary Creature — Vampire Cleric, mana cost {1}{B}{B}, owner /
///   controller wired.
/// - <b>Lifelink (CR 702.15)</b>: <see cref="KeywordAbility"/> marker so
///   <see cref="Majik.Core.Combat.CombatAbilities.HasLifelink"/> reads it
///   for the combat-damage lifegain pipeline (same wiring as Atraxa /
///   Daybreak Coronet / Heliod's grant target).
/// - <b>Lifegain triggered ability (CR 603.6a / CR 119.3)</b>:
///   "Whenever you gain life, each opponent loses that much life." Wired
///   via <see cref="Triggers.OnLifeGainedByPlayer"/> consuming
///   <see cref="LifeChangedEvent"/> filtered to the controller AND
///   strictly-positive deltas. The "that much" amount is the firing's own
///   <see cref="TriggeredAbility.TriggeringAmount"/>, so two gains on the
///   stack at once each drain their own amount.
///
/// ## Deferred (v1 gaps)
/// - <b>Live opponent enumeration without a resolver</b>: same gap as
///   <see cref="SheoldredTheApocalypseFactory"/> and Cliffhaven Vampire.
/// </summary>
[CardName("Vito, Thorn of the Dusk Rose")]
public static class VitoThornOfTheDuskRoseFactory
{
    public const string CardName = "Vito, Thorn of the Dusk Rose";
    public const string PrintedManaCost = "{2}{B}";
    public const int Power = 1;
    public const int Toughness = 3;

    /// <summary>
    /// Construct Vito with no live runtime services. The lifegain trigger is
    /// attached to the card; the engine binds it
    /// (<see cref="TriggerManager.BindCard"/>) and its drain clause reads
    /// "each opponent" from the resolution context
    /// (<see cref="ContextOpponents"/>).
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null);

    /// <summary>
    /// Construct Vito, Thorn of the Dusk Rose. When <paramref name="triggers"/>
    /// is supplied the trigger is registered for bus-driven firing.
    /// </summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Vampire, CardSubtype.Cleric });

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Lifelink — CR 702.15.
        // ----------------------------------------------------------------
        card.AddAbility(new KeywordAbility("Lifelink", card, owner));

        // ----------------------------------------------------------------
        // Lifegain trigger — CR 603.6a / 119.3 / 603.7.
        //   "Whenever you gain life, each opponent loses that much life."
        // Filter: LifeChangedEvent.Player == controller AND NewLife > Prev.
        // Resolution: drain this firing's amount from each opponent read off the
        // resolution context (ctx.Game.AllPlayers, filtered to non-controller /
        // not-lost), not from a captured resolver (mirrors Stormbreath #2540 /
        // Yawgmoth + Priest #2543 / Grist #2549).
        // ----------------------------------------------------------------
        TriggeredAbility? lifegainTrigger = null;

        var drainEffect = new Effect(
            $"{CardName}: each opponent loses that much life",
            ctx =>
            {
                var amount = lifegainTrigger?.TriggeringAmount ?? 0;
                if (amount <= 0) return ValueTask.CompletedTask;

                var controller = card.Controller ?? owner;
                foreach (var opp in ContextOpponents.Of(ctx, controller))
                {
                    Fx.LoseLife(opp, amount);
                }
                return ValueTask.CompletedTask;
            });

        lifegainTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnLifeGainedByPlayer(owner),
            effects: new IEffect[] { drainEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(lifegainTrigger);
        triggers?.RegisterTriggeredAbility(lifegainTrigger);

        return card;
    }

    /// <summary>
    /// Test hook — stamp the pending "that much" amount on
    /// <paramref name="vito"/> directly. Shape-only tests use this to
    /// assert the drain body without a life change.
    /// </summary>
    public static void SetPendingGainAmount(Creature vito, int amount)
    {
        ArgumentNullException.ThrowIfNull(vito);
        vito.Abilities.OfType<TriggeredAbility>()
            .Single(a => a.Condition.EventType == typeof(LifeChangedEvent))
            .SetTriggeringAmount(amount);
    }
}
