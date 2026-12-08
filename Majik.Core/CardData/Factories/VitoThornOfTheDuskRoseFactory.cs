using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Vito, Thorn of the Dusk Rose (Core Set 2021,
/// {2}{B}).
///
/// Legendary Creature — Vampire Cleric 1/3. Oracle text:
///   "Whenever you gain life, target opponent loses that much life.
///    {3}{B}{B}: Creatures you control gain lifelink until end of turn."
///
/// ## Implemented
/// - 1/3 Legendary Creature — Vampire Cleric, mana cost {2}{B}, owner /
///   controller wired. Vito has NO printed lifelink; he only grants it.
/// - <b>Lifegain triggered ability (CR 603.6a / CR 119.3)</b>:
///   "Whenever you gain life, target opponent loses that much life." Wired
///   via <see cref="Triggers.OnLifeGainedByPlayer"/> consuming
///   <see cref="LifeChangedEvent"/> filtered to the controller AND
///   strictly-positive deltas. The trigger has a 1..1 "target opponent"
///   request (CR 603.3d / 115.1), the effect rejects the controller and a
///   player who has lost (CR 608.2b). The "that much" amount is the firing's
///   own <see cref="TriggeredAbility.TriggeringAmount"/>, so two gains on the
///   stack at once each drain their own amount.
/// - <b>{3}{B}{B}: Creatures you control gain lifelink until end of turn
///   (CR 702.15 / 611.2c)</b>: on resolution the creatures the controller
///   controls at that moment each get a
///   <see cref="GrantKeywordUntilEndOfTurnEffect"/> (creatures entering later
///   do not gain it).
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
    /// (<see cref="TriggerManager.BindCard"/>) and its drain clause hits the
    /// chosen target opponent.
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
        // Lifegain trigger — CR 603.6a / 119.3 / 603.7.
        //   "Whenever you gain life, target opponent loses that much life."
        // Filter: LifeChangedEvent.Player == controller AND NewLife > Prev.
        // The opponent is chosen when the trigger is put on the stack
        // (CR 603.3d / 115.1); "that much" is this firing's own amount.
        // ----------------------------------------------------------------
        TriggeredAbility? lifegainTrigger = null;

        var drainEffect = new Effect(
            $"{CardName}: target opponent loses that much life",
            () =>
            {
                if (lifegainTrigger == null) return;
                var amount = lifegainTrigger.TriggeringAmount ?? 0;
                if (amount <= 0) return;

                var chosen = lifegainTrigger.ChosenTargets;
                if (chosen.Count == 0 || chosen[0].Count == 0) return;

                if (chosen[0][0] is not Player target) return;
                if (ReferenceEquals(target, card.Controller ?? owner)) return; // opponent only
                if (target.HasLost) return; // CR 608.2b

                Fx.LoseLife(target, amount);
            });

        lifegainTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnLifeGainedByPlayer(owner),
            effects: new IEffect[] { drainEffect },
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "target opponent",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Burn),
            });

        card.AddAbility(lifegainTrigger);
        triggers?.RegisterTriggeredAbility(lifegainTrigger);

        // ----------------------------------------------------------------
        // "{3}{B}{B}: Creatures you control gain lifelink until end of turn."
        // CR 611.2c — the affected set is fixed when the ability resolves.
        // ----------------------------------------------------------------
        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost("{3}{B}{B}") },
            effects: new IEffect[]
            {
                new Effect(
                    $"{CardName}: creatures you control gain lifelink until end of turn",
                    () => GrantLifelinkToTeam(card.Controller ?? owner)),
            }));

        return card;
    }

    /// <summary>
    /// Give every creature <paramref name="controller"/> controls right now
    /// lifelink until end of turn (CR 702.15, 611.2c, 514.2). Creatures without
    /// a wired <see cref="ContinuousEffectsService"/> are skipped (shape-only path).
    /// </summary>
    public static void GrantLifelinkToTeam(Player controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        foreach (var creature in controller.Zones.Battlefield.GetCards().Creatures().ToList())
        {
            creature.ActiveEffects?.Register(
                new GrantKeywordUntilEndOfTurnEffect(creature, "Lifelink"));
        }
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
