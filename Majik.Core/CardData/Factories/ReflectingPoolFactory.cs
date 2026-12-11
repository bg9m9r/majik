using System;
using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Reflecting Pool (Tempest).
///
/// Land. Oracle text (verified against Scryfall 2026-05-29):
///   "{T}: Add one mana of any type that a land you control could produce."
///
/// ## Modelling
/// A "type of mana" is one of the five colours plus colorless (CR 107.4c —
/// "There are five colors of mana … plus colorless mana"; CR 106.1b). So
/// Reflecting Pool offers exactly the union of mana types its controller's
/// lands could produce, and nothing more.
///
/// Like the other dynamic-output "any type/colour" lands in the engine —
/// Cavern of Souls (<see cref="CavernOfSoulsFactory"/>), Gemstone Caverns
/// (<see cref="GemstoneCavernsFactory"/>), City of Brass — this is modelled
/// as six fixed-type <see cref="ManaAbility"/> instances (W, U, B, R, G, C),
/// one per producible type. The engine has no single "modal" mana ability
/// that emits a player-chosen type, so the five-/six-instance split is the
/// established faithful representation (CR 605.1a — each is a separate mana
/// ability).
///
/// What makes Reflecting Pool distinct from the static any-colour lands is
/// that its set of producible types is <b>not fixed</b> — it is recomputed
/// every time legality is checked, from whatever lands the controller
/// currently controls. Each per-type ability therefore carries a
/// <c>canActivateCheck</c> that is live only while some land the controller
/// controls has an independent mana ability producing
/// that type. When the board has no land that could produce a given type,
/// that type's ability simply can't be activated — exactly the printed
/// "any type that a land you control could produce" gate.
///
/// ## Self-reference (CR 106.7-flavoured)
/// CR 106.7 checks the independent mana abilities of lands the player controls. Two
/// Pools alone have no mana type to reflect. A granted mana ability on either land can supply one.
///
/// ## Base shape from JSON
/// The plain nonbasic Land identity is materialised from the embedded JSON
/// definition (<c>reflecting-pool.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The six dynamic mana abilities
/// are layered on here because the JSON <c>ManaAbilityDefinition</c> schema
/// only carries a fixed <c>produces</c> colour — it has no field for a
/// board-state-dependent "any type a land you control could produce" gate
/// (same posture as <see cref="GhituEncampmentFactory"/>, whose animate
/// ability is also not expressible in the JSON schema).
/// </summary>
[CardName("Reflecting Pool")]
public static class ReflectingPoolFactory
{
    public const string CardName = "Reflecting Pool";
    public const string Slug = "reflecting-pool";

    /// <summary>
    /// Construct Reflecting Pool owned and controlled by <paramref name="owner"/>.
    /// </summary>
    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base identity (name + nonbasic Land type) from the embedded JSON.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var land = (Land)CardDefinitionFactory.Build(definition, owner);
        OracleManaBinder.BindReflectingPool(land, owner);
        return land;
    }
}
