using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// How a printed line names its own card (line-shape proof design 2.1, "Row"): the card's name, or
/// "this &lt;one of its own types or subtypes&gt;" (CR 201.5). The catalog uses <see cref="Mark"/> to group equivalent self-references. The grammar
/// keeps the validated spelling on each leaf for the printed round trip.
/// </summary>
public static class SelfReference
{
    /// <summary>The catalog marker for the card itself.</summary>
    public const string Mark = "~";

    private static readonly Regex TypeWord = new(@"[A-Za-z]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The line with the card's own name and "this &lt;its own type or subtype&gt;" replaced by <see cref="Mark"/>.</summary>
    public static string Normalise(string line, CardEntity card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var text = line;
        // A whole name only: "Ral" is not read inside "Rally".
        foreach (var name in Names(card).OrderByDescending(n => n.Length).ThenBy(n => n, StringComparer.Ordinal))
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])", Mark, RegexOptions.CultureInvariant);
        var words = string.Join('|', Nouns(card).Select(Regex.Escape));
        return words.Length == 0
            ? text
            : Regex.Replace(text, $@"\b[Tt]his (?:{words})\b", Mark, RegexOptions.CultureInvariant);
    }

    /// <summary>Recognise only a complete reference to this card (CR 201.5, 700.7).</summary>
    public static bool IsWholeReference(string words, CardEntity? card) =>
        words == Mark || (card is not null && Normalise(words, card) == Mark);

    private static IEnumerable<string> Names(CardEntity card) =>
        new[] { card.Name }.Concat(card.Name.Split(" // ")).Concat(card.Faces.Select(f => f.Name))
            .SelectMany(ShortForms).Where(n => n.Length > 0).Distinct();

    /// <summary>A legendary card's text may use the part of its name before the comma ("Akroma" for "Akroma, Angel of Fury"; CR 201.4).</summary>
    private static IEnumerable<string> ShortForms(string name)
    {
        yield return name;
        var comma = name.IndexOf(", ", StringComparison.Ordinal);
        if (comma > 0) yield return name[..comma];
    }

    private static IEnumerable<string> Nouns(CardEntity card)
    {
        var typeLines = new[] { card.TypeLine }.Concat(card.Faces.Select(f => f.TypeLine));
        foreach (var word in typeLines.SelectMany(t => TypeWord.Matches(t ?? string.Empty)).Select(m => m.Value).Distinct())
        {
            if (word is "Legendary" or "Basic" or "Snow" or "World" or "Tribal") continue;
            yield return word;
            if (char.IsUpper(word[0]) && word.Length > 1) yield return char.ToLowerInvariant(word[0]) + word[1..];
        }
        yield return "permanent";
    }
}
