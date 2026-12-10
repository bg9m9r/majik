using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "Target creature gets +3/+3 until end of turn." as the whole text of an instant or sorcery with one face (CR 611.2a,
/// 613.4c). The parameters are the changes as printed, as the card data prints them (a U+2212 minus sign is read as '-'): "+3/+3", "-2/-2".
/// </summary>
public sealed class TargetCreatureGetsFamily() : WholeLineFamily("target-creature-gets", "CR 611.2a", "CR 613.4c")
{
    private static readonly Regex Shape = new(
        @"^Target creature gets ([+-]\d+)/([+-]\d+) until end of turn\.$", RegexOptions.CultureInvariant);

    private static readonly Regex Parameters = new(@"^([+-]\d+)/([+-]\d+)$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        card is not null && LineText.HasOneFace(card) && (LineText.IsA(card, "Instant") || LineText.IsA(card, "Sorcery"))
        && Shape.Match(LineText.Bare(text).Replace('−', '-')) is { Success: true } m
            ? new LineReading(Name, $"{m.Groups[1].Value}/{m.Groups[2].Value}")
            : null;

    protected override string? PrintLine(LineReading reading) =>
        Parameters.IsMatch(reading.Parameters) ? $"Target creature gets {reading.Parameters} until end of turn." : null;
}
