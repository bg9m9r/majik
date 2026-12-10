using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Bloodthrone Vampire ({1}{B}): "Sacrifice a creature: This creature gets +2/+2 until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class BloodthroneVampire
{
    public const string CardName = "Bloodthrone Vampire";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{1}{B}", 1, 1)
        .WithSubtype(CardSubtype.Vampire)
        .Activated(static c => c.Sacrifice(ObjectFilter.Is(CardType.Creature), "a creature"), static t => { },
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(2), QuantityDef.Of(2)));
}
