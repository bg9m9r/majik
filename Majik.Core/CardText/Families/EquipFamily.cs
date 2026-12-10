using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>A line that is wholly "Equip [mana cost]" (CR 702.6). The parameter is the cost as printed: "{2}".</summary>
public sealed class EquipFamily() : WholeLineFamily("equip", "CR 702.6", "CR 207.2")
{
    private static readonly Regex Shape = new(@"^Equip ((?:\{[^{}]+\})+)$", RegexOptions.CultureInvariant);

    private static readonly Regex Cost = new(@"^(?:\{[^{}]+\})+$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        Shape.Match(LineText.Bare(text)) is { Success: true } m ? new LineReading(Name, m.Groups[1].Value) : null;

    protected override string? PrintLine(LineReading reading) => Cost.IsMatch(reading.Parameters) ? $"Equip {reading.Parameters}" : null;
}
