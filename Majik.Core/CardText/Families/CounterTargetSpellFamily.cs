using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "Counter target [kind] spell." as the one line of an instant or sorcery (CR 701.6, 115.4). The parameter is the kind
/// of spell, "any" when none is printed.
/// </summary>
public sealed class CounterTargetSpellFamily() : WholeLineFamily("counter-target-spell", "CR 701.6", "CR 115.4")
{
    private static readonly string[] Kinds = ["", "creature", "noncreature", "instant", "instant or sorcery", "artifact or enchantment"];

    protected override LineReading? ReadLine(string text, CardEntity? card)
    {
        if (card is null || !LineText.IsInstantOrSorcery(card)) return null;
        var m = Regex.Match(text, @"^Counter target (?:([a-z ]+) )?spell\.$", RegexOptions.CultureInvariant);
        if (!m.Success || !Kinds.Contains(m.Groups[1].Value)) return null;
        return new LineReading(Name, m.Groups[1].Value.Length == 0 ? "any" : m.Groups[1].Value);
    }

    protected override string? PrintLine(LineReading reading) =>
        reading.Parameters == "any" ? "Counter target spell."
        : reading.Parameters.Length > 0 && Kinds.Contains(reading.Parameters) ? $"Counter target {reading.Parameters} spell."
        : null;
}
