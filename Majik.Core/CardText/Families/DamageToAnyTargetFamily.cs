using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "[name] deals N damage to any target." as the one line of an instant or sorcery (CR 120, 115.4). The parameter is N.
/// </summary>
public sealed class DamageToAnyTargetFamily() : WholeLineFamily("damage-to-any-target", "CR 120.3", "CR 115.4")
{
    private static readonly Regex Number = new(@"^[0-9]+$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        card is not null && LineText.IsInstantOrSorcery(card)
        && Regex.Match(Normalised(text, card), "^" + Regex.Escape(OwnName) + @" deals (\d+) damage to any target\.$", RegexOptions.CultureInvariant)
            is { Success: true } m
            ? new LineReading(Name, m.Groups[1].Value)
            : null;

    protected override string? PrintLine(LineReading reading) =>
        Number.IsMatch(reading.Parameters) ? string.Create(CultureInfo.InvariantCulture, $"{OwnName} deals {reading.Parameters} damage to any target.") : null;
}
