using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

/// <summary>A level symbol grants its printed activation only within its inclusive counter range
/// (CR 711.2a–b). The ordinary layer-six grant tracks changes on this permanent.</summary>
public sealed record LevelBandActivation(PtEffects.Band Band, Seq<ActivatedAbilityDef> Activations) : FrameDef
{
    internal override IEnumerable<LinkDef> Reads => Activations.SelectMany(a => a.Reads);

    internal override void Materialize(FrameBuildContext context)
    {
        context.StaticEffect(source => PtEffects.LevelBands(source, [Band]));
        foreach (var activation in Activations)
            context.StaticEffect(source => AbilityEffects.HasWhile(source,
                ObjectFilter.SourceHasCounters(CounterType.Level, Band.MinLevel, Band.MaxLevel),
                new GrantedAbility(activation, bearer => [activation.Bind(bearer, bearer.Controller!)])));
    }
}
