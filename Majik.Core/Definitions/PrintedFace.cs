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
    private static readonly ImmutableHashSet<ManaColor> AllFive =
        [ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green];

    /// <summary>The characteristics of the face as printed (CR 707.2): its colours are those
    /// of the mana symbols in its cost and of its colour indicator (CR 105.2, 202.2, 204), unless
    /// its text defines them (CR 604.3).</summary>
    public ObjectCharacteristics ToCharacteristics()
    {
        // The one reading of a cost's colours (CardColors), the card's own.
        var colors = DefinedColors
            ?? Cards.CardColors.OfManaCost(ManaCost).Concat(ColorIndicator).ToImmutableHashSet();

        return new ObjectCharacteristics
        {
            Name = Name,
            ManaCost = ManaCost,
            Colors = colors,
            Types = [.. Types],
            Subtypes = [.. Subtypes],
            Supertypes = [.. Supertypes],
            Power = Power,
            Toughness = Toughness,
        };
    }

    /// <summary>CR 604.3, 604.3a — the colours the face's text gives it ("[this] is all colors.",
    /// "[this] is colorless."), or null when it says nothing. Devoid says the latter as a keyword
    /// (CR 702.114a), read with the face's other keywords (<see cref="Cards.CardColors"/>).</summary>
    internal ImmutableHashSet<ManaColor>? DefinedColors =>
        Says(" is all colors.") ? AllFive : Says(" is colorless.") ? [] : null;

    private bool Says(string words) => OracleText is { } text && text.Contains(words, StringComparison.Ordinal)
        && text.Split('\n').Any(line => line.StartsWith(Name + words, StringComparison.Ordinal));
}
