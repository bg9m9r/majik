using Majik.Core.Effects;
using Majik.Core.Layers;

namespace Majik.Core.Tests.Helpers;

/// <summary>The ability effects among registered effects, found by what their
/// definition says (structural step 6.8, #4590).</summary>
internal static class AbilityEffectQueries
{
    /// <summary>"Loses all abilities" (layer 6).</summary>
    public static IEnumerable<DefinedEffect> LosesAllAbilities(this IEnumerable<ContinuousEffect> effects) =>
        effects.OfType<DefinedEffect>().Where(DefinedEffects.RemovesAllAbilities);

    /// <summary>"Gains [keyword] until end of turn" on one object (layer 6).</summary>
    public static IEnumerable<DefinedEffect> KeywordGrantsUntilEndOfTurn(this IEnumerable<ContinuousEffect> effects) =>
        effects.OfType<DefinedEffect>().Where(e =>
            e.Anchor is not null && e.ExpiresAtEndOfTurn
            && e.Def.Parts.Any(p => p is LayerPart.Abilities { Change: AbilityChange.AddAbilities added }
                && added.Added.All(a => a is AbilityDef.Keyword)));

    /// <summary>Grants whose ability objects are on a bearer, made for one object (CR 613.1f).</summary>
    public static IEnumerable<DefinedEffect> AbilityGrants(this IEnumerable<ContinuousEffect> effects) =>
        effects.OfType<DefinedEffect>().Where(e => e.Grant is not null);
}
