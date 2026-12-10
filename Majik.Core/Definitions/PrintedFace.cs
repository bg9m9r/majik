using System.Collections.Immutable;
using System.Text.RegularExpressions;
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
    Seq<ManaColor> ColorIndicator = default) : IDefinitionData
{
    private static readonly Regex Symbol = new(@"\{([^}]*)\}", RegexOptions.Compiled);

    /// <summary>The characteristics of the face as printed (CR 707.2): its colours are those
    /// of the mana symbols in its cost and of its colour indicator (CR 105.2, 202.2, 204).</summary>
    public ObjectCharacteristics ToCharacteristics()
    {
        var colors = ImmutableHashSet.CreateBuilder<ManaColor>();
        foreach (Match symbol in Symbol.Matches(ManaCost))
            foreach (var letter in symbol.Groups[1].Value)
            {
                switch (letter)
                {
                    case 'W': colors.Add(ManaColor.White); break;
                    case 'U': colors.Add(ManaColor.Blue); break;
                    case 'B': colors.Add(ManaColor.Black); break;
                    case 'R': colors.Add(ManaColor.Red); break;
                    case 'G': colors.Add(ManaColor.Green); break;
                }
            }
        foreach (var color in ColorIndicator) colors.Add(color);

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
