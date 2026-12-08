namespace Majik.Core.ValueObjects;

/// <summary>
/// A set of the five colours (CR 105.1), such as a colour identity (CR 903.4).
/// The empty set is colourless.
/// </summary>
[Flags]
public enum ColorSet : byte
{
    Colorless = 0,
    White = 1,
    Blue = 2,
    Black = 4,
    Red = 8,
    Green = 16,
}

public static class ColorSets
{
    private const string Letters = "WUBRG";

    /// <summary>The colour of a mana symbol letter (W, U, B, R, G); colourless
    /// for any other character.</summary>
    public static ColorSet OfLetter(char letter) => letter switch
    {
        'W' => ColorSet.White,
        'U' => ColorSet.Blue,
        'B' => ColorSet.Black,
        'R' => ColorSet.Red,
        'G' => ColorSet.Green,
        _ => ColorSet.Colorless,
    };

    /// <summary>Reads the card data's colour list, a JSON array of colour
    /// letters in a string (<c>["R","W"]</c>).</summary>
    public static ColorSet Parse(string? jsonArray)
    {
        var set = ColorSet.Colorless;
        foreach (var c in jsonArray ?? "") set |= OfLetter(c);
        return set;
    }

    /// <summary>The union of the colours named by letter.</summary>
    public static ColorSet Of(IEnumerable<string>? letters)
    {
        var set = ColorSet.Colorless;
        foreach (var letter in letters ?? [])
        {
            if (letter.Length == 1) set |= OfLetter(letter[0]);
        }
        return set;
    }

    /// <summary>Every colour of <paramref name="inner"/> is in
    /// <paramref name="outer"/>.</summary>
    public static bool IsWithin(this ColorSet inner, ColorSet outer) => (inner & ~outer) == 0;

    /// <summary>The set as mana symbols in WUBRG order (<c>{W}{U}</c>), or
    /// "colourless".</summary>
    public static string Symbols(this ColorSet set)
    {
        if (set == ColorSet.Colorless) return "colourless";
        return string.Concat(Letters.Where(l => (set & OfLetter(l)) != 0).Select(l => "{" + l + "}"));
    }
}
