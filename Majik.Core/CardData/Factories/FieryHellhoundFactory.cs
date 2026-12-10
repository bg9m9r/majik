using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Fiery Hellhound ({1}{R}{R}, Creature - Elemental Dog 2/2): "{R}: This creature gets +1/+0
/// until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else
/// (the generator makes <c>Create(Player)</c> from it).
/// </summary>
[CardName("Fiery Hellhound")]
public static partial class FieryHellhoundFactory
{
    public const string CardName = "Fiery Hellhound";
    public const string PrintedManaCost = "{1}{R}{R}";
    public const string FirebreathingCost = "{R}";
    public const int Power = 2;
    public const int Toughness = 2;

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, PrintedManaCost, Power, Toughness)
        .WithSubtypes(CardSubtype.Elemental, CardSubtype.Dog)
        .Activated(static c => c.Mana(FirebreathingCost), static t => { },
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(0)));
}
