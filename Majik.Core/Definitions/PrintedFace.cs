using System.Collections.Immutable;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.ValueObjects;

namespace Majik.Core.Definitions;

/// <summary>
/// Line 0 of a face: what is printed on it apart from its abilities (name, mana cost, type
/// line, power and toughness, loyalty, colour indicator). It is the copiable values of
/// CR 707.2 for a face, and has one projection to <see cref="ObjectCharacteristics"/>,
/// which the build uses. It is not <see cref="ObjectCharacteristics"/> itself: that has no
/// loyalty and no colour indicator, and carries the controller.
/// </summary>
public sealed record PrintedFace(
    string Name,
    string ManaCost,
    Seq<CardType> Types,
    Seq<CardSubtype> Subtypes,
    Seq<CardSupertype> Supertypes,
    int? Power = null,
    int? Toughness = null,
    int? Loyalty = null,
    Seq<ManaColor> ColorIndicator = default,
    string? TypeLine = null,
    string? PrintedPower = null,
    string? PrintedToughness = null,
    int? Defense = null,
    Seq<ManaColor>? PrintedColors = null,
    string? OracleText = null) : IDefinitionData
{
    /// <summary>The characteristics of the face as printed (CR 707.2): its colours are those
    /// of the mana symbols in its cost and of its colour indicator (CR 105.2, 202.2, 204), or all
    /// five when its text says it is all colors (CR 604.3; Awaken the Maelstrom has no mana cost
    /// and no indicator).</summary>
    public ObjectCharacteristics ToCharacteristics()
    {
        // The one reading of a cost's colours (CardColors), the card's own.
        var colors = Cards.CardColors.OfManaCost(ManaCost).ToImmutableHashSet().ToBuilder();
        foreach (var color in ColorIndicator) colors.Add(color);
        if (OracleText?.Contains(" is all colors.", StringComparison.Ordinal) == true
            && OracleText.Split('\n').Any(line => line.StartsWith($"{Name} is all colors.", StringComparison.Ordinal)))
            colors.UnionWith([ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green]);

        return new ObjectCharacteristics
        {
            Name = Name,
            ManaCost = ManaCost,
            Colors = colors.ToImmutable(),
            Types = [.. Types],
            Subtypes = [.. Subtypes],
            Supertypes = [.. Supertypes],
            Power = Power,
            Toughness = Toughness,
        };
    }
}
