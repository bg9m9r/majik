using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Wall of Fire ({1}{R}{R}, Creature - Wall 0/5): "Defender" and "{R}: This creature gets +1/+0
/// until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName("Wall of Fire")]
public static partial class WallOfFireFactory
{
    public const string CardName = "Wall of Fire";
    public const string PrintedManaCost = "{1}{R}{R}";
    public const string FirebreathingCost = "{R}";
    public const int Power = 0;
    public const int Toughness = 5;

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, PrintedManaCost, Power, Toughness)
        .WithSubtype(CardSubtype.Wall)
        .WithKeyword("Defender")
        .Activated(static c => c.Mana(FirebreathingCost), static t => { },
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(0)));
}
