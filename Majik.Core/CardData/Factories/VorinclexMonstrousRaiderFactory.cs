using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

[CardName("Vorinclex, Monstrous Raider")]
public static class VorinclexMonstrousRaiderFactory
{
    private static readonly CardDefinition Definition = CardDefinitionLoader.FromEmbeddedResource("vorinclex-monstrous-raider");

    public static Creature Create(Player owner) => (Creature)CardDefinitionFactory.Build(Definition, owner);

    public static Creature Create(CardBuildContext ctx)
    {
        var source = Create(ctx.Owner);
        ctx.WhileOnBattlefield(source, static (bearer, services) =>
            CounterPlacementByPlayer.Register(bearer, services.Replacements, CounterAmountChange.Twice, CounterAmountChange.HalfRoundedDown));
        return source;
    }
}
