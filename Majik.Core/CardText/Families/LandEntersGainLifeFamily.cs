using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>"When this land enters, you gain 1 life." (CR 603.2, 119.1): a gain land. The parameter is the life, 1 to 99.</summary>
public sealed class LandEntersGainLifeFamily() : WholeLineFamily("land-enters-gain-life", "CR 603.6a", "CR 119.1")
{
    private static readonly Regex Shape = new(@"^When this land enters, you gain ([1-9][0-9]?) life\.$", RegexOptions.CultureInvariant);

    private static readonly Regex Parameters = new(@"^[1-9][0-9]?$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        Shape.Match(text) is { Success: true } m ? new LineReading(Name, m.Groups[1].Value) : null;

    protected override string? PrintLine(LineReading reading) =>
        Parameters.IsMatch(reading.Parameters) ? $"When this land enters, you gain {reading.Parameters} life." : null;
}
