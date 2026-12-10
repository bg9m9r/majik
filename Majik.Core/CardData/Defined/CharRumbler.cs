using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Char-Rumbler ({2}{R}{R}): "Double strike" and "{R}: This creature gets +1/+0 until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class CharRumbler
{
    public const string CardName = "Char-Rumbler";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{2}{R}{R}", -1, 3)
        .WithSubtype(CardSubtype.Elemental)
        .WithKeyword("Double strike")
        .Activated(static c => c.Mana("{R}"), static t => { },
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(0)));
}
