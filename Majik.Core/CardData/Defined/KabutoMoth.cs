using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Kabuto Moth ({2}{W}): "Flying" and "{T}: Target creature gets +1/+2 until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class KabutoMoth
{
    public const string CardName = "Kabuto Moth";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{2}{W}", 1, 2)
        .WithSubtype(CardSubtype.Spirit)
        .WithKeyword("Flying")
        .Activated(static c => c.Tap(), static t => t.Target("target creature"),
            EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(1), QuantityDef.Of(2)));
}
