using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// A printed line that is wholly "This [permanent] enters tapped." (CR 614.1c: a replacement effect of the permanent's
/// own). The parameter is "this". The line says "land", "artifact", "creature", "enchantment" or "permanent" by the
/// permanent's own kind (<see cref="LineReading.Self"/>). A condition ("… unless you control two or fewer other lands.",
/// "If you control two or more other lands, …") is not this family's.
/// </summary>
public sealed class EntersTappedFamily() : WholeLineFamily("enters-tapped", "CR 614.1c", "CR 614.12")
{
    private static readonly string[] Kinds = ["land", "artifact", "creature", "enchantment", "permanent"];

    private static readonly Regex Shape = new(
        @"^This (?<kind>land|artifact|creature|enchantment|permanent) enters tapped\.$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        Shape.Match(text) is { Success: true } m ? new LineReading(Name, "this", m.Groups["kind"].Value) : null;

    protected override string? PrintLine(LineReading reading) =>
        reading.Parameters == "this" && reading.Self is not null && Kinds.Contains(reading.Self)
            ? $"This {reading.Self} enters tapped." : null;

    protected override string? SelfOf(CardEntity? card) => card is null ? null
        : LineText.IsA(card, "Land") ? "land" : LineText.IsA(card, "Creature") ? "creature"
        : LineText.IsA(card, "Artifact") ? "artifact" : LineText.IsA(card, "Enchantment") ? "enchantment" : "permanent";
}
