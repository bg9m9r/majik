using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Reassembling Skeleton (Magic 2010 / Modern
/// reprints, {1}{B}).
///
/// Creature — Skeleton Warrior 1/1. Oracle text (verified against Scryfall):
///   "{1}{B}: Return this card from your graveyard to the battlefield
///    tapped."
///
/// The base shape (name, Creature type, Skeleton + Warrior subtypes,
/// {1}{B}, 1/1) is materialised from the embedded JSON definition
/// (<c>reassembling-skeleton.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The one printed ability is
/// built from the card's text by
/// <see cref="Majik.Core.Abilities.PrintedZoneAbilities"/>.
/// </summary>
[CardName("Reassembling Skeleton")]
public static class ReassemblingSkeletonFactory
{
    public const string CardName = "Reassembling Skeleton";
    public const string Slug = "reassembling-skeleton";

    /// <summary>
    /// Construct Reassembling Skeleton (name, Creature type, Skeleton +
    /// Warrior subtypes, {1}{B}, 1/1). This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Skeleton + Warrior subtypes, {1}{B}, 1/1).
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        return card;
    }
}
