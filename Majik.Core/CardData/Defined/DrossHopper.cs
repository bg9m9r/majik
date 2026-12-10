using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Dross Hopper ({1}{B}): "Sacrifice a creature: This creature gains flying until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class DrossHopper
{
    public const string CardName = "Dross Hopper";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{1}{B}", 2, 1)
        .WithSubtypes(CardSubtype.Phyrexian, CardSubtype.Insect, CardSubtype.Horror)
        .Activated(static c => c.Sacrifice(ObjectFilter.Is(CardType.Creature), "a creature"), static t => { },
            EffectDef.Grant(new Affected.ThisObject(), "Flying"));
}
