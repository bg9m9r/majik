using Majik.Core.Cards;
using Majik.Core.Layers;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1e, 105.3 — the engine's colour-changing effects, each a
/// <see cref="ContinuousEffectDef"/> (structural step 6.7, #4589). Setting
/// colours replaces the ones the object had; adding keeps them.
/// </summary>
public static class ColorEffects
{
    private static readonly ManaColor[] AllFive =
        [ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green];

    /// <summary>"Becomes [colours]", of the effect a resolving ability creates on
    /// the object itself (a manland's animation, CR 611.2).</summary>
    public static DefinedEffect BecomesColors(
        Permanent target, IEnumerable<ManaColor> colors, bool untilEndOfTurn = true)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new(
            new ContinuousEffectDef(
                Selector.Source, [Set(colors)], untilEndOfTurn ? DurationDef.UntilEndOfTurn : DurationDef.Indefinite),
            Layer.Color, target, fromItself: true, whileOnBattlefield: true);
    }

    /// <summary>"[Objects] are [colours]"; no colours makes them colourless.</summary>
    public static DefinedStaticEffect SetColors(Permanent source, Selector affects, IEnumerable<ManaColor> colors) =>
        Static(source, affects, Set(colors));

    /// <summary>"[Objects] are all colors".</summary>
    public static DefinedStaticEffect AllColors(Permanent source, Selector affects) =>
        SetColors(source, affects, AllFive);

    /// <summary>"[Objects] are [colours] in addition to their other colors".</summary>
    public static DefinedStaticEffect AddColors(Permanent source, Selector affects, IEnumerable<ManaColor> colors) =>
        Static(source, affects, new LayerPart.Color(ColorChange.Add(Colours(colors))));

    private static LayerPart Set(IEnumerable<ManaColor> colors) =>
        new LayerPart.Color(ColorChange.Set(Colours(colors)));

    /// <summary>CR 105.1 — generic and colourless mana are not colours.</summary>
    private static ManaColor[] Colours(IEnumerable<ManaColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        return colors.Where(c => c != ManaColor.Generic && c != ManaColor.Colorless).Distinct().ToArray();
    }

    private static DefinedStaticEffect Static(Permanent source, Selector affects, LayerPart part) =>
        new(ContinuousEffectDef.Of(affects, part), Layer.Color,
            source ?? throw new ArgumentNullException(nameof(source)));
}
