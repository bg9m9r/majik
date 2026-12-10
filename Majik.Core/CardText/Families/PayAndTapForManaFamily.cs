using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "{1}, {T}: Add {U}{B}." or "{1}, {T}: Add one mana of any color." (CR 605, 106.1): the one-generic filter ability.
/// The parameters are the generic cost, then the mana: "1;UB", "1;any color".
/// </summary>
public sealed class PayAndTapForManaFamily() : WholeLineFamily("pay-and-tap-for-mana", "CR 605", "CR 106.1")
{
    /// <summary>The line of #4999: one mana of a colour chosen as the ability is activated.</summary>
    public const string AnyColorLine = "{1}, {T}: Add one mana of any color.";

    public const string AnyColor = "any color";

    private static readonly Regex Shape = new(@"^\{1\}, \{T\}: Add ((?:\{[WUBRGC]\}){1,3})\.$", RegexOptions.CultureInvariant);

    private static readonly Regex Mana = new(@"^1;([WUBRGC]{1,3})$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        text == AnyColorLine ? new LineReading(Name, "1;" + AnyColor)
        : Shape.Match(text) is { Success: true } m ? new LineReading(Name, "1;" + LineText.Letters(m.Groups[1].Value))
        : null;

    protected override string? PrintLine(LineReading reading) =>
        reading.Parameters == "1;" + AnyColor ? AnyColorLine
        : Mana.Match(reading.Parameters) is { Success: true } m ? $"{{1}}, {{T}}: Add {LineText.Symbols(m.Groups[1].Value)}."
        : null;
}
