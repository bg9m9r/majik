using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "{T}: Add {R} or {W}. This land deals 1 damage to you." (CR 605, 120): a pain land or artifact. The parameters
/// are the two colours and the damage: "R or W;1". The line says "land" or "artifact" by the card's own kind
/// (<see cref="LineReading.Self"/>).
/// </summary>
public sealed class TapForManaAndDamageFamily() : WholeLineFamily("tap-for-mana-and-damage", "CR 605", "CR 120")
{
    private static readonly Regex Shape = new(
        @"^\{T\}: Add \{([WUBRG])\} or \{([WUBRG])\}\. This (land|artifact) deals 1 damage to you\.$", RegexOptions.CultureInvariant);

    private static readonly Regex Parameters = new(@"^([WUBRG]) or ([WUBRG]);1$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        Shape.Match(text) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            ? new LineReading(Name, $"{m.Groups[1].Value} or {m.Groups[2].Value};1", m.Groups[3].Value)
            : null;

    protected override string? PrintLine(LineReading reading) =>
        Parameters.Match(reading.Parameters) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            && reading.Self is "land" or "artifact"
            ? $"{{T}}: Add {{{m.Groups[1].Value}}} or {{{m.Groups[2].Value}}}. This {reading.Self} deals 1 damage to you."
            : null;

    protected override string? SelfOf(CardEntity? card) => card is null ? null : LineText.IsA(card, "Land") ? "land" : "artifact";
}
