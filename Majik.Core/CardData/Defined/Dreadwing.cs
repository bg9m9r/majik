using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Dreadwing ({B}): "{1}{U}{R}: This creature gets +3/+0 and gains flying until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class Dreadwing
{
    public const string CardName = "Dreadwing";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{B}", 1, 1)
        .WithSubtype(CardSubtype.Zombie)
        .Activated(static c => c.Mana("{1}{U}{R}"), static t => { },
            new EffectDef.Sequence(Seq.Of(
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(3), QuantityDef.Of(0)),
                EffectDef.Grant(new Affected.ThisObject(), "Flying"))));
}
