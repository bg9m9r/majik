using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Viscid Lemures ({4}{B}): "{0}: This creature gets -1/-0 and gains swampwalk until end of turn." The card is its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class ViscidLemures
{
    public const string CardName = "Viscid Lemures";

    public static CardDefinition Definition { get; } = CardDefinition.Creature(CardName, "{4}{B}", 4, 3)
        .WithSubtype(CardSubtype.Spirit)
        .Activated(static c => c.Mana("{0}"), static t => { },
            new EffectDef.Sequence(Seq.Of(
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(-1), QuantityDef.Of(0)),
                EffectDef.Grant(new Affected.ThisObject(), "Swampwalk"))));
}
