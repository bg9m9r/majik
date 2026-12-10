using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Scute Swarm (Zendikar Rising, {1}{G}).
///
/// Creature — Insect 1/1. Oracle text (verified against Scryfall):
///   "Landfall — Whenever a land you control enters, create a 1/1 green
///    Insect creature token. If you control six or more lands, create a
///    token that's a copy of this creature instead."
///
/// Same landfall trigger plumbing as <see cref="PlatedGeopedeFactory"/> /
/// <see cref="SteppeLynxFactory"/> (the shared
/// <see cref="Triggers.OnLandEntersUnderControl"/> predicate, CR 603.6a;
/// base shape materialised from the embedded JSON definition
/// <c>scute-swarm.json</c> via <see cref="CardDefinitionLoader.FromEmbeddedResource"/>
/// + <see cref="CardDefinitionFactory.Build"/>), but the resolve body mints
/// a token instead of pumping: a vanilla 1/1 green Insect under the normal
/// case, or — when the controller commands six or more lands — a token
/// that's a copy of Scute Swarm itself (CR 706.2). The self-copy is the
/// engine of the card's exponential snowball: each copy is itself a Scute
/// Swarm carrying the same landfall trigger, so the next land drop doubles
/// the swarm.
///
/// The six-land branch uses the permanent's copiable values on resolution,
/// including its last known values if it has left the battlefield (Rule 608.2h).
/// </summary>
[CardName("Scute Swarm")]
public static class ScuteSwarmFactory
{
    public const string CardName = "Scute Swarm";
    public const string Slug = "scute-swarm";
    public const int Power = 1;
    public const int Toughness = 1;

    /// <summary>CR 603.4 — "If you control six or more lands" intervening-if
    /// threshold; checked on resolution.</summary>
    public const int LandThreshold = 6;

    /// <summary>Name of the vanilla token minted under the normal case.</summary>
    public const string InsectTokenName = "Insect";

    /// <summary>
    /// Construct Scute Swarm with no live <see cref="ZoneService"/> /
    /// <see cref="TriggerManager"/> wiring. The landfall trigger is attached
    /// for shape inspection but not registered with a bus, and the self-copy
    /// branch falls back to a direct battlefield placement without trigger
    /// registration. Suitable for shape / dispatcher tests. This is the
    /// overload <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner) => Create(owner, zones: null, triggers: null);

    /// <summary>
    /// Construct Scute Swarm. When <paramref name="triggers"/> is supplied the
    /// landfall trigger is registered so a
    /// <see cref="Majik.Core.Events.CardMovedEvent"/> for a land entering under
    /// the controller's control automatically queues the ability; the same
    /// manager is used to register the OWN landfall trigger of any self-copy
    /// token minted on the six-or-more-lands branch (CR 706.2) so the swarm
    /// snowballs on later land drops. When <paramref name="zones"/> is supplied
    /// minted tokens route through <see cref="TokenFactory.CreateOnBattlefield"/>
    /// using the service so each token publishes
    /// <see cref="Majik.Core.Events.CardMovedEvent"/> on battlefield entry.
    /// </summary>
    public static Creature Create(Player owner, ZoneService? zones, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Insect subtype, {1}{G}, 1/1). The JSON carries no abilities —
        // the landfall trigger is layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // ----------------------------------------------------------------
        // Landfall — CR 603.1 / 603.6a / CR 702.142.
        //   "Whenever a land you control enters, create a 1/1 green Insect
        //    creature token. If you control six or more lands, create a
        //    token that's a copy of this creature instead."
        // Predicate shared with Steppe Lynx / Plated Geopede / Lotus Cobra.
        // No target: the effect names no target. The intervening "if" land
        // count is checked at RESOLUTION (CR 603.4), reading the controller's
        // live battlefield.
        // ----------------------------------------------------------------
        var landfallEffect = Effect.WithContext(
            $"{CardName}: landfall — create a 1/1 green Insect token (a copy of this creature if you control {LandThreshold}+ lands)",
            rc =>
            {
                var controller = rc.You(abilitySource);
                if (CountLands(controller) >= LandThreshold)
                {
                    // CR 706.2 — create a token that's a copy of this creature.
                    TokenFactory.CreateCopies(abilitySource, controller, zones: ResolvingGame.Zones(rc, zones), sourceObject: rc.SourceObject);
                }
                else
                {
                    // CR 111 — create one 1/1 green Insect creature token.
                    TokenFactory.CreateOnBattlefield(VanillaInsectSpec, controller, ResolvingGame.Zones(rc, zones));
                }
            });

        var landfallTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnLandEntersUnderControl(owner),
            effects: new IEffect[] { landfallEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(landfallTrigger);
        triggers?.RegisterTriggeredAbility(landfallTrigger);

        return card;
    }

    /// <summary>CR 111.4 — the 1/1 green Insect token spec minted on the
    /// normal (fewer-than-six-lands) landfall branch.</summary>
    private static TokenFactory.TokenSpec VanillaInsectSpec => new(
        Name: InsectTokenName,
        Power: 1,
        Toughness: 1,
        Subtypes: new[] { CardSubtype.Insect },
        Colors: new[] { ManaColor.Green });

    /// <summary>
    /// CR 603.4 intervening-if count — the number of lands
    /// <paramref name="controller"/> controls, read at resolution.
    /// </summary>
    private static int CountLands(Player controller) =>
        controller.Zones.Battlefield.GetCards().Count(c => c.HasType(CardType.Land));

}
