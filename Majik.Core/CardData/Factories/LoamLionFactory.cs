using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Loam Lion — {W} 1/1. "This creature gets +1/+2 as long as you control a Forest."
/// A layer 7c effect (CR 613.4c), as data, while it is on the battlefield; the
/// condition is read from the permanents its controller has at that moment.
/// </summary>
[CardName("Loam Lion")]
public static class LoamLionFactory
{
    public const string CardName = "Loam Lion";
    public const string Slug = "loam-lion";

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => PtEffects.WhileYouControl(
            card, ObjectFilter.Is(CardSubtype.Forest), power: 1, toughness: 2));
        return card;
    }

    /// <summary>The printed characteristics, with no game.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return (Creature)CardDefinitionFactory.Build(CardDefinitionLoader.FromEmbeddedResource(Slug), owner);
    }
}
