using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Megatog ({4}{R}{R}): "Sacrifice an artifact: This creature gets +3/+3 and gains trample until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class Megatog
{
    public const string CardName = "Megatog";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{4}{R}{R}", 3, 4)
        .WithSubtype(CardSubtype.Atog)
        .Activated(static c => c.Sacrifice(ObjectFilter.Is(CardType.Artifact), "an artifact"), static t => { },
            new EffectDef.Sequence(Seq.Of(
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(3), QuantityDef.Of(3)),
                EffectDef.Grant(new Affected.ThisObject(), "Trample"))));
}
