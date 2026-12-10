using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Defined;

/// <summary>
/// Buccaneer's Bravado ({1}{R}, Instant): "Choose one - / Target creature gets +1/+1 and gains
/// first strike until end of turn. / Target Pirate gets +1/+1 and gains double strike until end of
/// turn." A modal spell (CR 700.2): each mode has its own target (CR 700.2c), a mode with no legal
/// target cannot be chosen (CR 700.2a), and the effect is done as the spell resolves. The card is
/// its <see cref="Definition"/>, built by
/// <see cref="DefinitionBuild.Build(CardDefinition, Players.Player)"/> and nothing else.
/// </summary>
[CardName(CardName)]
public static partial class BuccaneersBravado
{
    public const string CardName = "Buccaneer's Bravado";

    public static CardDefinition Definition { get; } = CardDefinition.Instant(CardName, "{1}{R}")
        .Spell(static t => { }, new EffectDef.Modal(1, 1, Seq.Of(
            new ModeDef(
                "Target creature gets +1/+1 and gains first strike until end of turn.",
                Seq.Of(TargetSpec.Target("target creature")),
                new EffectDef.Sequence(Seq.Of(
                    EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(1), QuantityDef.Of(1)),
                    EffectDef.Grant(new Affected.Target(0), "First strike")))),
            new ModeDef(
                "Target Pirate gets +1/+1 and gains double strike until end of turn.",
                Seq.Of(TargetSpec.Target("target Pirate")),
                new EffectDef.Sequence(Seq.Of(
                    EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(1), QuantityDef.Of(1)),
                    EffectDef.Grant(new Affected.Target(0), "Double strike")))))));
}
