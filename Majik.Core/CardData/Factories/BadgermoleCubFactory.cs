using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Badgermole Cub (Bloomburrow).
///
/// Creature — Badger Mole {G} 2/2. Oracle text:
///   "When this creature enters, earthbend 1. (Target land you control becomes
///    a 0/0 creature with haste that's still a land. Put a +1/+1 counter on it.
///    When it dies or is exiled, return it to the battlefield tapped.)
///    Whenever you tap a creature for mana, add an additional {G}."
///
/// ## Implemented
/// - Correct name, type (Creature), subtypes Badger and Mole
///   (printed "Badger Mole", CR 205.3m; #4128), mana cost ({G}),
///   power/toughness (2/2).
/// - <b>Earthbend 1 ETB</b> (CR 701.59 / 603.6a): an ETB
///   <see cref="TriggeredAbility"/> with a unified
///   <see cref="TargetRequest"/> for "target land you control". On
///   resolution it routes the chosen land through
///   <see cref="EarthbendAction.Apply(Permanent, Player, int, ContinuousEffectsService?)"/>
///   — the land gets a +1/+1 counter and is animated into a 0/0
///   creature with haste that's still a land (so a 0/0 base +1/+1 = 1/1,
///   surfacing through the layer system's creature-row upgrade). The live
///   <see cref="ContinuousEffectsService"/> is read from this card's
///   <see cref="Permanent.ActiveEffects"/> at resolution (the prod build path
///   wires it). The TriggerManager auto-binds this card on its ETB
///   <see cref="CardMovedEvent"/>, so the trigger fires in a real match
///   without explicit registration.
///
/// - <b>"Whenever you tap a creature for mana, add an additional {G}"</b>
///   (CR 605.1b — a triggered mana ability that triggers on mana being
///   produced and itself produces mana): a <see cref="TriggeredAbility"/>
///   subscribing to <see cref="ManaAbilityActivatedEvent"/> (published by
///   <see cref="Majik.Core.Services.ManaAbilityActivator"/> after the
///   activator's pool is topped up — the same surface Utopia Sprawl /
///   Mirari's Wake consume). The condition matches when the activator is
///   THIS card's controller ("you", CR 109.5) AND the tapped source is a
///   <see cref="Creature"/>. The effect adds an additional {G} to that
///   controller's mana pool via <see cref="Player.AddManaToPool"/>.
/// </summary>
[CardName("Badgermole Cub")]
public static class BadgermoleCubFactory
{
    public const string CardName = "Badgermole Cub";

    public static CardDef Define() => CardDef
        .Creature(CardName, "{1}{G}", power: 2, toughness: 2)
        .WithSubtypes(CardSubtype.Badger, CardSubtype.Mole);

    /// <summary>
    /// Build Badgermole Cub with its Earthbend-1 ETB trigger attached. Used by
    /// the source-generated dispatcher and the prod routed build path
    /// (<c>NamedCardFactory.Create</c>). The ETB trigger targets a land the
    /// controller controls and earthbends it on resolution; the live
    /// <see cref="ContinuousEffectsService"/> is resolved from the card's
    /// <see cref="Permanent.ActiveEffects"/> when the animate effects register.
    /// </summary>
    public static Creature Create(Player owner) => Create(owner, triggers: null);

    /// <summary>
    /// Build a fully-wired Badgermole Cub. The Earthbend-1 ETB trigger and the
    /// "whenever you tap a creature for mana, add an additional {G}" triggered
    /// mana ability are both attached to the card's
    /// <see cref="Card.Abilities"/> collection; when <paramref name="triggers"/>
    /// is supplied the tap-for-mana trigger is also registered with the
    /// <see cref="TriggerManager"/> for immediate resolution (the
    /// ETB trigger auto-binds on its <see cref="CardMovedEvent"/>).
    /// </summary>
    public static Creature Create(Player owner, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefRuntime.Build(Define(), owner);
        Permanent abilitySource = card;
        card.SetController(owner);

        TriggeredAbility? etbTrigger = null;

        var etbCondition = new EventTriggerCondition<CardMovedEvent>(
            (e, _) => ReferenceEquals(e.Card, abilitySource) && e.ToZone == ZoneType.Battlefield);

        var etbEffect = Effect.WithContext(
            "Badgermole Cub — earthbend 1 (animate target land you control)",
            rc =>
            {
                if (etbTrigger == null) return;

                var chosen = etbTrigger.ChosenTargets;
                if (chosen.Count == 0 || chosen[0].Count == 0) return;

                // "target land you control" — any permanent whose types
                // include Land, INCLUDING a Land Creature (Dryad Arbor) built
                // as a Creature C# instance. Filter on the land TYPE, not the
                // Land C# class (CR 701.59).
                if (chosen[0][0] is not Permanent land
                    || !land.HasType(CardType.Land)) return;
                // CR 608.2b — target must still be a land the controller
                // controls on the battlefield at resolution.
                if (land.Zone != ZoneType.Battlefield) return;

                var controller = rc.You(abilitySource);

                // Earthbend 1 (CR 701.59). The live CES drives the animate
                // continuous effect; EarthbendAction falls back to the land's
                // ActiveEffects when card.ActiveEffects is null.
                EarthbendAction.Apply(land, controller, 1, abilitySource.ActiveEffects);
            });

        etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: etbCondition,
            effects: new[] { etbEffect },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Matching(
                        "target land you control",
                        static view => {
                            var controller = view.Viewer;
                            return controller.Zones.Battlefield.GetCards()
                                .OfType<Permanent>()
                                .Where(p => p.HasType(CardType.Land))
                                .Cast<object>()
                                .ToList();
                        }),
                    BotIntent.None),
            });

        card.AddAbility(etbTrigger);

        var tapTrigger = new TriggeredManaAbility(card, owner, ManaTriggerEvent.TappedForMana,
            static (trigger, mana) => ReferenceEquals(trigger.Controller, mana.Player)
                && mana.Source is Permanent p && p.IsEffectivelyCreature(),
            static (_, _) => [ManaCost.OneOf(ManaColor.Green)]);

        card.AddAbility(tapTrigger);
        triggers?.RegisterTriggeredAbility(tapTrigger);

        return card;
    }
}
