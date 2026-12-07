using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Vito, Thorn of the Dusk Rose (Core Set 2021,
/// {1}{B}{B}).
///
/// Legendary Creature — Vampire Cleric 1/3. Oracle text:
///   "Lifelink
///    Whenever you gain life, target opponent loses that much life."
///
/// ## Implemented (v1)
/// - 1/3 Legendary Creature — Vampire Cleric, mana cost {1}{B}{B}, owner /
///   controller wired.
/// - <b>Lifelink (CR 702.15)</b>: <see cref="KeywordAbility"/> marker so
///   <see cref="Majik.Core.Combat.CombatAbilities.HasLifelink"/> reads it
///   for the combat-damage lifegain pipeline (same wiring as Atraxa /
///   Daybreak Coronet / Heliod's grant target).
/// - <b>Lifegain triggered ability (CR 603.6a / CR 119.3)</b>:
///   "Whenever you gain life, target opponent loses that much life." The
///   trigger condition matches the controller's strictly-positive
///   <see cref="LifeChangedEvent"/> deltas and records the amount; the
///   targeted opponent loses it on resolution.
///
/// ## Deferred (v1 gaps)
/// - <b>One amount per card, not per firing</b>: two life gains before either
///   trigger resolves both drain the later amount.
/// </summary>
[CardName("Vito, Thorn of the Dusk Rose")]
public static class VitoThornOfTheDuskRoseFactory
{
    public const string CardName = "Vito, Thorn of the Dusk Rose";
    public const string PrintedManaCost = "{2}{B}";
    public const int Power = 1;
    public const int Toughness = 3;

    // Identity-keyed slot for the "that much" amount, written by the trigger
    // condition (or the test hook) and read by the trigger Effect.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Creature, AmountSlot>
        _pendingAmounts = new();

    private sealed class AmountSlot
    {
        public int Amount;
    }

    /// <summary>
    /// Construct Vito as a deck card is built; the lifegain trigger is bound
    /// by <see cref="TriggerManager.BindCard"/> when Vito changes zones.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null);

    /// <summary>
    /// Construct Vito, Thorn of the Dusk Rose. When
    /// <paramref name="triggers"/> is supplied the trigger is registered for
    /// bus-driven firing.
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

        // The amount slot the trigger condition and SetPendingGainAmount write.
        var slot = new AmountSlot { Amount = 0 };
        _pendingAmounts.AddOrUpdate(card, slot);

        // ----------------------------------------------------------------
        // Lifegain trigger — CR 603.6a / 119.3.
        //   "Whenever you gain life, target opponent loses that much life."
        // ----------------------------------------------------------------
        TriggeredAbility? lifegainTrigger = null;
        var drainEffect = new Effect(
            $"{CardName}: target opponent loses that much life",
            ctx =>
            {
                var amount = slot.Amount;
                if (amount <= 0) return ValueTask.CompletedTask;

                // One targeted opponent, however many there are (CR 115.1).
                ContextOpponents.Target(lifegainTrigger!.ChosenTargets, card.Controller ?? owner)
                    ?.LoseLife(amount);
                return ValueTask.CompletedTask;
            });

        lifegainTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<LifeChangedEvent>((e, _) =>
            {
                if (!ReferenceEquals(e.Player, card.Controller ?? owner)) return false;
                var gained = e.NewLife - e.PreviousLife;
                if (gained <= 0) return false;
                slot.Amount = gained; // "that much" (CR 603.2)
                return true;
            }),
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

        return card;
    }

    /// <summary>
    /// Test hook — stamp the pending "that much" amount on
    /// <paramref name="vito"/> directly, for a test that resolves the trigger
    /// without firing it.
    /// </summary>
    public static void SetPendingGainAmount(Creature vito, int amount)
    {
        if (vito == null) throw new ArgumentNullException(nameof(vito));
        if (_pendingAmounts.TryGetValue(vito, out var slot))
        {
            slot.Amount = amount;
        }
    }
}
