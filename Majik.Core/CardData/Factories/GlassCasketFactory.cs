using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Glass Casket (Throne of Eldraine, {1}{W}).
///
/// Artifact. Oracle text (verified against Scryfall):
///   "When this artifact enters, exile target creature an opponent controls
///    with mana value 3 or less until this artifact leaves the battlefield."
///
/// Its single entry trigger chooses a target (CR 603.6a, 601.2c) and checks it again on resolution
/// (CR 608.2b, 202.3). A successful exile creates a one-shot return tied to
/// this battlefield object, as it does for <see cref="PortableHoleFactory"/>
/// and Banishing Light (CR 610.3). If the object has already left, its
/// ability exiles nothing (CR 610.3c).
/// </summary>
[CardName("Glass Casket")]
public static class GlassCasketFactory
{
    public const string CardName = "Glass Casket";
    public const string PrintedManaCost = "{1}{W}";

    /// <summary>The printed "mana value 3 or less" cap (CR 202.3).</summary>
    public const int MaxTargetManaValue = 3;

    /// <summary>
    /// Construct Glass Casket with its entry trigger attached.
    /// </summary>
    public static Artifact Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null);

    /// <summary>
    /// Construct Glass Casket and register its entry trigger when
    /// <paramref name="triggers"/> is supplied.
    /// </summary>
    public static Artifact Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Artifact(
            CardName,
            PrintedManaCost,
            supertypes: null,
            subtypes: null);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // #4120 — "exile … until this artifact leaves the battlefield": the
        // shared mechanism exiles only while Glass Casket is still the object
        // its ability triggered for (CR 610.3c, 400.7) and returns the card at
        // once when it leaves (CR 610.3).
        var until = ExileUntilSourceLeaves.For(card, owner, triggers);

        // ----------------------------------------------------------------
        // ETB triggered ability — CR 603.6a / CR 701.21.
        //   "When this artifact enters, exile target creature an opponent
        //    controls with mana value 3 or less until this artifact leaves
        //    the battlefield."
        // ----------------------------------------------------------------
        TriggeredAbility? etbTrigger = null;
        var etbCondition = Triggers.OnEnterBattlefieldSelf(card);

        var etbEffect = new Effect(
            $"{card.Name}: exile target creature an opponent controls with mv ≤ 3 (CR 701.21)",
            async rc =>
            {
                if (etbTrigger == null) return;
                var chosen = etbTrigger.ChosenTargets;
                if (chosen.Count == 0 || chosen[0].Count == 0) return;

                if (chosen[0][0] is not Permanent target) return;

                // CR 608.2b — illegal-on-resolution checks.
                if (target.Zone != ZoneType.Battlefield) return;
                // CR 202.3 — printed "target creature" filter.
                if (!target.HasType(CardType.Creature)) return;
                // CR 109.5 — must be an opponent's permanent at resolution.
                if (ReferenceEquals(target.Controller, rc.You(abilitySource))) return;
                // CR 202.3 — printed "mana value 3 or less" cap.
                if (target.ManaCostValue.TotalValue > MaxTargetManaValue) return;

                // CR 701.21 — exile until Glass Casket leaves.
                await until.ExileAsync(rc, target, etbTrigger).ConfigureAwait(false);
            });

        etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: etbCondition,
            effects: new IEffect[] { etbEffect },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Target("target creature an opponent controls with mana value 3 or less"),
                    BotIntent.Removal),
            });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        return card;
    }
}
