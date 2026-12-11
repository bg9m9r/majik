using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

[CardName(CardName)]
public static partial class Channel
{
    public const string CardName = "Channel";

    public static CardDefinition Definition { get; } = CardDefinition.Sorcery(CardName, "{G}{G}")
        .Spell(static _ => { }, new EffectDef.PayLifeForManaUntilEndOfTurn(1, "{C}"));
}
