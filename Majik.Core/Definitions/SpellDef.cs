using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;

namespace Majik.Core.Definitions;

/// <summary>
/// The spell ability of an instant or a sorcery (CR 113.3a): the targets it names and what
/// it does as it resolves. A modal spell's effect is an <see cref="EffectDef.Modal"/>, whose
/// modes hold their own targets (CR 700.2c); its own targets are then empty. It stays a plain
/// record on <see cref="FaceDef.Spell"/> and becomes the engine's
/// <see cref="SpellDefinition"/>, so the cast goes through the one existing path.
/// </summary>
public sealed record SpellDef : IDefinitionData
{
    public SpellDef(Seq<TargetSpec> targets, EffectDef effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        DefinitionTargets.RefuseRuntimeBound(targets);
        if (effect is EffectDef.Modal && targets.Count > 0)
            throw new ArgumentException("A modal spell's targets belong to its modes (CR 700.2c).", nameof(targets));
        Targets = targets;
        Effect = effect;
    }

    public Seq<TargetSpec> Targets { get; }

    public EffectDef Effect { get; }

    /// <summary>The spell the engine casts, for <paramref name="card"/> printed with
    /// <paramref name="printed"/>.</summary>
    internal SpellDefinition ToSpellDefinition(ICard card, PrintedFace printed)
    {
        var effect = Effect;
        // What was chosen as the spell was cast (CR 601.2b-c, 700.2) is the cast's parameters: the
        // effect reads them through its context, as a template's effect reads them.
        IReadOnlyList<IEffect> Effects(ChosenSpellParams chosen) =>
            [new Effect($"{card.Name}: spell", resolution => effect.Resolve(new EffectContext(
                resolution with
                {
                    ChosenTargets = chosen.Targets,
                    ChosenModes = chosen.ModeIndexes ?? (chosen.ModeIndex is { } mode ? [mode] : null),
                    ChosenX = chosen.X,
                },
                card)))];
        var hasX = ManaCost.Parse(printed.ManaCost).HasX;

        if (effect is not EffectDef.Modal modal)
        {
            return new SpellDefinition(
                Modes: Array.Empty<string>(),
                HasVariableX: hasX,
                TargetRequests: [.. Targets.Select(spec => TargetRequest.For(spec, effect.Intent))],
                EffectFactory: Effects);
        }

        // CR 700.2 — mode m's requests carry its index; the cast lays the slots out mode by mode.
        // A request is optional until its mode is chosen, then it has its printed minimum.
        var requests = new List<TargetRequest>();
        for (var mode = 0; mode < modal.Modes.Count; mode++)
            foreach (var spec in modal.Modes[mode].Targets)
                requests.Add(TargetRequest.For(
                    spec with { Min = 0}, modal.Modes[mode].Effect.Intent, printedMinTargets: spec.Min, modeIndex: mode));
        return new SpellDefinition(
            Modes: [.. modal.Modes.Select(mode => mode.Text)],
            HasVariableX: hasX,
            TargetRequests: requests,
            EffectFactory: Effects,
            ModeIntents: [.. modal.Modes.Select(mode => mode.Effect.Intent)],
            MinModes: modal.Min,
            MaxModes: modal.Max);
    }
}
