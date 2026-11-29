using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Reliquary Tower (Conflux and many reprints).
///
/// Land. Oracle text (verified against Scryfall):
///   "You have no maximum hand size.
///    {T}: Add {C}."
///
/// ## Why it gets its own factory
/// Same skeleton as <see cref="RoadsideReliquaryFactory"/> /
/// <see cref="WastesFactory"/>: a colourless-mana land whose printed
/// "{T}: Add {C}" ability ships in the embedded JSON
/// (<c>reliquary-tower.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource(string)"/> +
/// <see cref="CardDefinitionFactory"/>. No new engine mechanic is required for
/// the mana half, and the static "no maximum hand size" rider is a documented
/// no-op against the current engine (see Deferred, below).
///
/// ## Implemented (v1)
/// - Card identity (Land, no printed supertypes / subtypes) from the JSON
///   definition, plus owner / controller wiring.
/// - <b>{T}: Add {C}</b> — single <see cref="Majik.Core.Abilities.ManaAbility"/>
///   (CR 605.1), declared in the JSON. {C} folds to one colourless mana via
///   <see cref="Majik.Core.ValueObjects.ManaCost.Parse"/>. This is the card's
///   fully-observable behaviour.
/// - <b>"You have no maximum hand size."</b> (CR 402.2) — a
///   <see cref="Majik.Core.Rules.NoMaximumHandSizeAbility"/>: while the land is
///   on the battlefield its controller has no maximum hand size, so the
///   cleanup step (CR 514.1) discards nothing.
/// </summary>
[CardName("Reliquary Tower")]
public static class ReliquaryTowerFactory
{
    public const string CardName = "Reliquary Tower";
    public const string Slug = "reliquary-tower";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>
    /// Construct Reliquary Tower owned and controlled by
    /// <paramref name="owner"/>. The {T}: Add {C} mana ability comes from the
    /// embedded JSON; "You have no maximum hand size." is a
    /// <see cref="Majik.Core.Rules.NoMaximumHandSizeAbility"/>.
    /// </summary>
    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape (name, Land, {T}: Add {C}) from the embedded JSON.
        var land = (Land)CardDefinitionFactory.Build(Definition, owner);
        land.SetOwner(owner);
        land.SetController(owner);

        // CR 402.2 — "You have no maximum hand size."
        land.AddAbility(new Majik.Core.Rules.NoMaximumHandSizeAbility(land));

        return land;
    }
}
