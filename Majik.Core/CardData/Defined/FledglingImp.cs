using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Fledgling Imp ({2}{B}): "{B}, Discard a card: This creature gains flying until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class FledglingImp
{
    public const string CardName = "Fledgling Imp";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{2}{B}", 2, 2)
        .WithSubtype(CardSubtype.Imp)
        .Activated(static c => c.Mana("{B}").Discard(), static t => { },
            EffectDef.Grant(new Affected.ThisObject(), "Flying"));
}
