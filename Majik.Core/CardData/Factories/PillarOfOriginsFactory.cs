using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Pillar of Origins ({2} artifact). Oracle text:
///   "As this artifact enters, choose a creature type.
///    {T}: Add one mana of any color. Spend this mana only to cast a creature
///    spell of the chosen type."
///
/// #4160 — the body (five restricted mana abilities) comes from the card's JSON
/// definition, whose printed restriction reads the chosen type when the mana is
/// spent (<see cref="Majik.Core.Mana.PrintedSpendRestriction"/>, CR 106.4). In a
/// game its controller is asked for the type as it enters (CR 614.12).
/// </summary>
[CardName("Pillar of Origins")]
public static class PillarOfOriginsFactory
{
    public const string CardName = "Pillar of Origins";
    public const string Slug = "pillar-of-origins";

    /// <summary>The card shape (no choice is asked).</summary>
    public static Artifact Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return (Artifact)CardDefinitionFactory.Build(CardDefinitionLoader.FromEmbeddedResource(Slug), owner);
    }

    /// <summary>The card as a game builds it: asks for the creature type as it
    /// enters.</summary>
    public static Artifact Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        CreatureTypeChoice.AskAsItEnters(ctx, card);
        return card;
    }
}
