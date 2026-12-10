using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Atog ({1}{R}): "Sacrifice an artifact: This creature gets +2/+2 until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class Atog
{
    public const string CardName = "Atog";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{1}{R}", 1, 2)
        .WithSubtype(CardSubtype.Atog)
        .Activated(static c => c.Sacrifice(ObjectFilter.Is(CardType.Artifact), "an artifact"), static t => { },
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(2), QuantityDef.Of(2)));
}
