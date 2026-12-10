using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

/// <summary>One mode of a modal spell (CR 700.2): the printed text after a bullet, the
/// targets it names and what it does. Its targets are its own (CR 700.2c).</summary>
public sealed record ModeDef : IDefinitionData
{
    public ModeDef(string text, Seq<TargetSpec> targets, EffectDef effect)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(effect);
        DefinitionTargets.RefuseRuntimeBound(targets);
        Text = text;
        Targets = targets;
        Effect = effect;
    }

    public string Text { get; }

    public Seq<TargetSpec> Targets { get; }

    public EffectDef Effect { get; }
}
