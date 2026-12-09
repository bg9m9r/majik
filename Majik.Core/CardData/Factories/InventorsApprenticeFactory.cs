using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Inventor's Apprentice — {R} 1/2. "This creature gets +1/+1 as long as you control an artifact."
/// A layer 7c effect (CR 613.4c), as data, while it is on the battlefield; the
/// condition is read from the permanents its controller has at that moment.
/// </summary>
[CardName("Inventor's Apprentice")]
public static class InventorsApprenticeFactory
{
    public const string CardName = "Inventor's Apprentice";
    public const string Slug = "inventors-apprentice";

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => PtEffects.WhileYouControl(
            card, ObjectFilter.Is(CardType.Artifact), power: 1, toughness: 1));
        return card;
    }

    /// <summary>The printed characteristics, with no game.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return (Creature)CardDefinitionFactory.Build(CardDefinitionLoader.FromEmbeddedResource(Slug), owner);
    }
}
