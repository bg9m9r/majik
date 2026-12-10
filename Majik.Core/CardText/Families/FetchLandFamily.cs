using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "{T}, Pay 1 life, Sacrifice this land: Search your library for an Island or Swamp card, put it onto the battlefield,
/// then shuffle." (CR 701.23, 305.6). The parameters are the two basic land types as printed: "Island or Swamp".
/// </summary>
public sealed class FetchLandFamily() : WholeLineFamily("fetch-land", "CR 701.23", "CR 305.6")
{
    private static readonly Regex Shape = new(
        @"^\{T\}, Pay 1 life, Sacrifice this land: Search your library for an? (Plains|Island|Swamp|Mountain|Forest) or (Plains|Island|Swamp|Mountain|Forest) card, put it onto the battlefield, then shuffle\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Parameters = new(@"^(Plains|Island|Swamp|Mountain|Forest) or (Plains|Island|Swamp|Mountain|Forest)$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        Shape.Match(text) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            ? new LineReading(Name, $"{m.Groups[1].Value} or {m.Groups[2].Value}")
            : null;

    protected override string? PrintLine(LineReading reading) =>
        Parameters.Match(reading.Parameters) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            ? $"{{T}}, Pay 1 life, Sacrifice this land: Search your library for {LineText.Article(m.Groups[1].Value)} {m.Groups[1].Value} or {m.Groups[2].Value} card, put it onto the battlefield, then shuffle."
            : null;
}
