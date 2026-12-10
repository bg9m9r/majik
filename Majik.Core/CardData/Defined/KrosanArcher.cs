using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Krosan Archer ({3}{G}): "Reach" and "{G}, Discard a card: This creature gets +0/+2 until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class KrosanArcher
{
    public const string CardName = "Krosan Archer";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{3}{G}", 2, 3)
        .WithSubtypes(CardSubtype.Centaur, CardSubtype.Archer)
        .WithKeyword("Reach")
        .Activated(static c => c.Mana("{G}").Discard(), static t => { },
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(0), QuantityDef.Of(2)));
}
