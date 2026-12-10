using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Aven Trooper ({3}{W}): "Flying" and "{2}{W}, Discard a card: This creature gets +1/+2 until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class AvenTrooper
{
    public const string CardName = "Aven Trooper";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{3}{W}", 1, 1)
        .WithSubtypes(CardSubtype.Bird, CardSubtype.Soldier)
        .WithKeyword("Flying")
        .Activated(static c => c.Mana("{2}{W}").Discard(), static t => { },
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(2)));
}
