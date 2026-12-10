using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "Draw a card." / "Draw two cards." as the one line of an instant or sorcery (CR 121.1). The parameter is the
/// number of cards, 1 to 5.
/// </summary>
public sealed class DrawCardsFamily() : WholeLineFamily("draw-cards", "CR 121.1")
{
    private static readonly IReadOnlyDictionary<string, int> Counts = new Dictionary<string, int>
    {
        ["a card"] = 1, ["two cards"] = 2, ["three cards"] = 3, ["four cards"] = 4, ["five cards"] = 5,
    };

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        card is not null && LineText.IsInstantOrSorcery(card)
        && Regex.Match(text, @"^Draw ([a-z ]+)\.$", RegexOptions.CultureInvariant) is { Success: true } m
        && Counts.TryGetValue(m.Groups[1].Value, out var n)
            ? new LineReading(Name, n.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : null;

    protected override string? PrintLine(LineReading reading) =>
        int.TryParse(reading.Parameters, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
        && Counts.FirstOrDefault(c => c.Value == n) is { Key: not null } count
        && n.ToString(System.Globalization.CultureInfo.InvariantCulture) == reading.Parameters
            ? $"Draw {count.Key}."
            : null;
}
