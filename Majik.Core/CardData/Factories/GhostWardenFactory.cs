using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Ghost Warden ({1}{W}, Creature - Spirit 1/1): "{T}: Target creature gets +1/+1 until end of
/// turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class GhostWardenFactory
{
    public const string CardName = "Ghost Warden";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{1}{W}", 1, 1)
        .WithSubtype(CardSubtype.Spirit)
        .Activated(static c => c.Tap(), static t => t.Target("target creature"),
            EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(1), QuantityDef.Of(1)));
}
