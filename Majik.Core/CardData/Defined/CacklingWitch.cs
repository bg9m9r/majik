using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Cackling Witch ({1}{B}): "{X}{B}, {T}, Discard a card: Target creature gets +X/+0 until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class CacklingWitch
{
    public const string CardName = "Cackling Witch";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{1}{B}", 1, 1)
        .WithSubtypes(CardSubtype.Human, CardSubtype.Spellshaper)
        .Activated(static c => c.Mana("{X}{B}").Tap().Discard(), static t => t.Target("target creature"),
            EffectDef.Pump(new Affected.Target(0), QuantityDef.AnnouncedX, QuantityDef.Of(0)));
}
