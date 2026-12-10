using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "Destroy target [permanent types]." as the one line of an instant or sorcery (CR 701.8, 115.4). The parameters are
/// the card types a permanent of the line may have, in printed order, joined by " or ": "artifact or enchantment".
/// "permanent" and "nonland permanent" are all the types, and all but land.
/// </summary>
public sealed class DestroyTargetFamily() : WholeLineFamily("destroy-target", "CR 701.8", "CR 115.4", "CR 110.4")
{
    private static readonly string[] Types = ["artifact", "creature", "enchantment", "land", "planeswalker"];

    protected override LineReading? ReadLine(string text, CardEntity? card)
    {
        if (card is null || !LineText.IsInstantOrSorcery(card)) return null;
        var m = Regex.Match(text, @"^Destroy target ([a-z, ]+)\.$", RegexOptions.CultureInvariant);
        if (!m.Success) return null;
        var kinds = Kinds(m.Groups[1].Value);
        return kinds is null ? null : new LineReading(Name, string.Join(" or ", kinds));
    }

    private static IReadOnlyList<string>? Kinds(string phrase)
    {
        if (phrase == "permanent") return Types;
        if (phrase == "nonland permanent") return Types.Where(t => t != "land").ToList();
        var parts = phrase.Replace(", or ", ", ", StringComparison.Ordinal).Replace(" or ", ", ", StringComparison.Ordinal).Split(", ");
        return parts.All(Types.Contains) && parts.Distinct().Count() == parts.Length ? parts : null;
    }

    protected override string? PrintLine(LineReading reading)
    {
        var kinds = reading.Parameters.Split(" or ");
        if (kinds.Any(k => !Types.Contains(k)) || kinds.Distinct().Count() != kinds.Length) return null;
        // The printed form: "permanent" for every type, "nonland permanent" for all but land, else "a or b" / "a, b, or c" (CR 110.4).
        var phrase = kinds.Length == Types.Length ? "permanent"
            : kinds.Length == Types.Length - 1 && !kinds.Contains("land") ? "nonland permanent"
            : kinds.Length == 1 ? kinds[0]
            : kinds.Length == 2 ? $"{kinds[0]} or {kinds[1]}"
            : string.Join(", ", kinds[..^1]) + ", or " + kinds[^1];
        return $"Destroy target {phrase}.";
    }
}
