using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Relentless Hunter ({1}{R}{G}): "{1}{R}{G}: This creature gets +1/+1 and gains trample until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class RelentlessHunter
{
    public const string CardName = "Relentless Hunter";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{1}{R}{G}", 3, 3)
        .WithSubtypes(CardSubtype.Human, CardSubtype.Warrior)
        .Activated(static c => c.Mana("{1}{R}{G}"), static t => { },
            new EffectDef.Sequence(Seq.Of(
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(1)),
                EffectDef.Grant(new Affected.ThisObject(), "Trample"))));
}
