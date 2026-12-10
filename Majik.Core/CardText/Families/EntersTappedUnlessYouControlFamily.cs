using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "This land enters tapped unless you control a Mountain or a Plains." (CR 305.7, 614.1c): a check land. The
/// parameters are the two basic land types as printed: "Mountain or Plains".
/// </summary>
public sealed class EntersTappedUnlessYouControlFamily() : WholeLineFamily("enters-tapped-unless-you-control", "CR 614.1c", "CR 305.6")
{
    private static readonly Regex Shape = new(
        @"^This land enters tapped unless you control an? (Plains|Island|Swamp|Mountain|Forest) or an? (Plains|Island|Swamp|Mountain|Forest)\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Parameters = new(@"^(Plains|Island|Swamp|Mountain|Forest) or (Plains|Island|Swamp|Mountain|Forest)$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        Shape.Match(text) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            ? new LineReading(Name, $"{m.Groups[1].Value} or {m.Groups[2].Value}")
            : null;

    protected override string? PrintLine(LineReading reading) =>
        Parameters.Match(reading.Parameters) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            ? $"This land enters tapped unless you control {LineText.Article(m.Groups[1].Value)} {m.Groups[1].Value} or {LineText.Article(m.Groups[2].Value)} {m.Groups[2].Value}."
            : null;
}
