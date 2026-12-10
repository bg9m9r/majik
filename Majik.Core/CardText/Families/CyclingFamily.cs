using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// A line that is wholly "Cycling [cost]" (CR 702.29). The parameter is the cost: the mana as printed ("{1}{U}"), or
/// "pay 2 life".
/// </summary>
public sealed class CyclingFamily() : WholeLineFamily("cycling", "CR 702.29", "CR 207.2")
{
    private static readonly Regex ForMana = new(@"^Cycling ((?:\{[^{}]+\})+)$", RegexOptions.CultureInvariant);

    private static readonly Regex ForLife = new(@"^Cycling—Pay (\d+) life\.$", RegexOptions.CultureInvariant);

    private static readonly Regex Mana = new(@"^(?:\{[^{}]+\})+$", RegexOptions.CultureInvariant);

    private static readonly Regex Life = new(@"^pay (\d+) life$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card)
    {
        var bare = LineText.Bare(text);
        if (ForMana.Match(bare) is { Success: true } mana) return new LineReading(Name, mana.Groups[1].Value);
        return ForLife.Match(bare) is { Success: true } life ? new LineReading(Name, $"pay {life.Groups[1].Value} life") : null;
    }

    protected override string? PrintLine(LineReading reading) =>
        Mana.IsMatch(reading.Parameters) ? $"Cycling {reading.Parameters}"
        : Life.Match(reading.Parameters) is { Success: true } m ? $"Cycling—Pay {m.Groups[1].Value} life."
        : null;
}
