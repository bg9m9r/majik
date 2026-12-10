using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Boa Constrictor ({4}{G}): "{T}: This creature gets +3/+3 until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class BoaConstrictor
{
    public const string CardName = "Boa Constrictor";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{4}{G}", 3, 3)
        .WithSubtype(CardSubtype.Snake)
        .Activated(static c => c.Tap(), static t => { },
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(3), QuantityDef.Of(3)));
}
