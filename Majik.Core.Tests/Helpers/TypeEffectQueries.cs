using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Layers;

namespace Majik.Core.Tests.Helpers;

/// <summary>The type effects among registered effects, found by what their
/// definition says (structural step 6.7, #4589).</summary>
internal static class TypeEffectQueries
{
    /// <summary>"... becomes a creature": layer 4 adds Creature to the object itself.</summary>
    public static IEnumerable<DefinedEffect> Animations(this IEnumerable<ContinuousEffect> effects) =>
        effects.TypeAdditions(CardType.Creature);

    /// <summary>"... is a(n) [type] in addition to its other types", on one object.</summary>
    public static IEnumerable<DefinedEffect> TypeAdditions(this IEnumerable<ContinuousEffect> effects, CardType type) =>
        effects.OfType<DefinedEffect>()
            .Where(e => e.Anchor is not null && Added(e) is { } added && added.Types.Contains(type));

    private static TypeChange.AddTypes? Added(DefinedEffect effect) =>
        effect.Def.Parts.OfType<LayerPart.Type>().Select(p => p.Change).OfType<TypeChange.AddTypes>().SingleOrDefault();

    extension(DefinedEffect effect)
    {
        /// <summary>The object a type effect applies to.</summary>
        public Permanent Target => effect.Anchor!;

        /// <summary>The subtypes a type addition gives.</summary>
        public IReadOnlyList<CardSubtype> Subtypes => Added(effect)!.Subtypes;

        /// <summary>The card types it gives besides Creature.</summary>
        public IReadOnlyList<CardType> ExtraTypes => Added(effect)!.Types.Where(t => t != CardType.Creature).ToList();

        /// <summary>The keywords its layer 6 part gives.</summary>
        public IReadOnlyList<string> Keywords => effect.Def.Parts.OfType<LayerPart.Abilities>()
            .SelectMany(p => ((AbilityChange.AddAbilities)p.Change).Added)
            .OfType<AbilityDef.Keyword>().Select(k => k.Name).ToList();
    }
}
