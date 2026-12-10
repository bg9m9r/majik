using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Evolution Sage (War of the Spark, {2}{G}).
///
/// Creature — Elf Druid 3/2. Oracle text:
///   "Landfall — Whenever a land you control enters, proliferate. (Choose any
///    number of permanents and/or players, then give each another counter of
///    each kind already there.)"
///
/// ## Shape source
/// Card identity (name, {2}{G}, 3/2, Elf Druid) is loaded from
/// <c>Majik.Core/CardData/Cards/evolution-sage.json</c> via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built through
/// <see cref="CardDefinitionFactory"/>. The landfall trigger is attached in
/// code below.
///
/// ## Implemented (v1)
/// - 3/2 Creature — Elf Druid, mana cost {2}{G}, owner / controller wired.
/// - <b>Landfall triggered ability</b> (CR 603.1 / 603.6a / CR 702.142) —
///   fires on a <see cref="Majik.Core.Events.CardMovedEvent"/> filtered to
///   "a land entering the battlefield under the controller's control" via the
///   shared <see cref="Triggers.OnLandEntersUnderControl"/> predicate (same
///   predicate as <see cref="SteppeLynxFactory"/> / <see cref="HedronCrabFactory"/>).
///   No <see cref="TargetRequest"/>: proliferate does not target (CR 701.34a).
/// - <b>Resolve — proliferate</b>: the engine's one proliferate primitive,
///   <see cref="Majik.Core.Primitives.Proliferate"/>. The controller chooses any
///   number of permanents and players with counters; each gets one more counter
///   of each kind it has.
///
/// ## Deferred (v1 gaps)
/// - <b>Trigger registration</b>: the shape-only <see cref="Create(Player)"/>
///   path attaches the trigger to the card for inspection but does not register
///   it with a bus. Use the <see cref="Create(Player, TriggerManager)"/>
///   overload for live firing.
/// </summary>
[CardName("Evolution Sage")]
public static class EvolutionSageFactory
{
    public const string CardName = "Evolution Sage";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("evolution-sage");

    /// <summary>
    /// Construct Evolution Sage with no live <see cref="TriggerManager"/>
    /// wiring. The landfall trigger is attached for shape inspection but not
    /// registered with a bus. Suitable for shape / dispatcher tests.
    /// </summary>
    public static Creature Create(Player owner) => Create(owner, triggers: null);

    /// <summary>
    /// Construct Evolution Sage. When <paramref name="triggers"/> is supplied
    /// the landfall trigger is registered so a
    /// <see cref="Majik.Core.Events.CardMovedEvent"/> for a land entering under
    /// the controller's control automatically queues the ability.
    /// </summary>
    public static Creature Create(Player owner, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Landfall — CR 603.1 / 603.6a / CR 702.142.
        //   "Whenever a land you control enters, proliferate."
        // Predicate is shared with Steppe Lynx / Hedron Crab / Lotus Cobra.
        // No target (CR 701.34a): the controller chooses what to proliferate
        // on resolution, through the engine's one primitive.
        // ----------------------------------------------------------------
        var proliferateEffect = new Majik.Core.Primitives.ProliferateEffect(
            $"{CardName}: landfall — proliferate (CR 701.34)",
            () => abilitySource.Controller ?? owner);

        var landfallTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnLandEntersUnderControl(owner),
            effects: new IEffect[] { proliferateEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(landfallTrigger);
        triggers?.RegisterTriggeredAbility(landfallTrigger);

        return card;
    }
}
