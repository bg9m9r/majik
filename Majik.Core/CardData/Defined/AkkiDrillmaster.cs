using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Akki Drillmaster ({2}{R}): "{T}: Target creature gains haste until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class AkkiDrillmaster
{
    public const string CardName = "Akki Drillmaster";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{2}{R}", 2, 2)
        .WithSubtypes(CardSubtype.Goblin, CardSubtype.Shaman)
        .Activated(static c => c.Tap(), static t => t.Target("target creature"),
            EffectDef.Grant(new Affected.Target(0), "Haste"));
}
