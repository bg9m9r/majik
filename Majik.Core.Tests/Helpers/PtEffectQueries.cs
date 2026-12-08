using Majik.Core.Effects;
using Majik.Core.Layers;

namespace Majik.Core.Tests.Helpers;

/// <summary>The power and toughness effects among registered effects, found by
/// what their definition says (structural step 6.6, #4588).</summary>
internal static class PtEffectQueries
{
    /// <summary>"Gets +p/+t until end of turn" on one object (7c).</summary>
    public static IEnumerable<DefinedEffect> PumpsUntilEndOfTurn(this IEnumerable<ContinuousEffect> effects) =>
        effects.OfType<DefinedEffect>()
            .Where(e => e.Anchor is not null && e.ExpiresAtEndOfTurn && e.Def.Parts.Any(p => p is LayerPart.PtModify));

    /// <summary>The base power and toughness an animated permanent's own ability sets (7b).</summary>
    public static IEnumerable<DefinedEffect> AnimatedBasePts(this IEnumerable<ContinuousEffect> effects) =>
        effects.OfType<DefinedEffect>()
            .Where(e => e.Source is not null && e.Def.Parts.Any(p => p is LayerPart.PtSet));

    /// <summary>An emblem's anthem: a player's, on no one object.</summary>
    public static IEnumerable<DefinedEffect> EmblemAnthems(this IEnumerable<ContinuousEffect> effects) =>
        effects.OfType<DefinedEffect>().Where(e => e.Anchor is null);

    extension(DefinedEffect effect)
    {
        /// <summary>The power a 7b definition sets.</summary>
        public int? NewPower => effect.Def.Parts.OfType<LayerPart.PtSet>().Single().Formula.Power?.Fixed;

        /// <summary>The toughness a 7b definition sets.</summary>
        public int? NewToughness => effect.Def.Parts.OfType<LayerPart.PtSet>().Single().Formula.Toughness?.Fixed;
    }
}
