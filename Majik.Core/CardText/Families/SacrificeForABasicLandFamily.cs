using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "{T}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then
/// shuffle." with an optional "{1}, " before {T} (CR 701.23, 305.6). The parameters are the generic cost and where
/// the land goes: "0;tapped", "1;tapped".
/// </summary>
public sealed class SacrificeForABasicLandFamily() : WholeLineFamily("sacrifice-for-a-basic-land", "CR 701.23", "CR 305.6")
{
    private static readonly Regex Shape = new(
        @"^(?:\{([1-9])\}, )?\{T\}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Parameters = new(@"^([0-9]);tapped$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        Shape.Match(text) is { Success: true } m ? new LineReading(Name, (m.Groups[1].Success ? m.Groups[1].Value : "0") + ";tapped") : null;

    protected override string? PrintLine(LineReading reading) =>
        Parameters.Match(reading.Parameters) is { Success: true } m
            ? (m.Groups[1].Value == "0" ? "" : $"{{{m.Groups[1].Value}}}, ")
                + "{T}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle."
            : null;
}
