using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Cards.Types;

namespace Majik.Core.CardText;

/// <summary>
/// How a printed line names its own card (line-shape proof design 2.1, "Row"): the card's name, a legendary card's shortened
/// name (CR 201.5c), or "this &lt;one of its own types or subtypes&gt;" (CR 201.5). The catalog uses <see cref="Mark"/> to group equivalent self-references. The grammar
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
        foreach (var (name, beforeATitle) in Names(card).OrderByDescending(n => n.Name.Length).ThenBy(n => n.Name, StringComparer.Ordinal))
        {
            // A name cut before its title is not read where more of a name follows ("Tuktuk the Returned" is no Tuktuk the
            // Explorer) or where the words ask for a card by name.
            var (before, after) = beforeATitle ? (@"(?<!named )", @"(?! (?:(?:the|of) )?\p{Lu})") : ("", "");
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){before}{Regex.Escape(name)}(?![\p{{L}}\p{{N}}]){after}", Mark, RegexOptions.CultureInvariant);
        }
        var words = string.Join('|', Nouns(card).Select(Regex.Escape));
        return words.Length == 0
            ? text
            : Regex.Replace(text, $@"\b[Tt]his (?:{words})\b", Mark, RegexOptions.CultureInvariant);
    }

    /// <summary>Recognise only a complete reference to this card (CR 201.5, 700.7).</summary>
    public static bool IsWholeReference(string words, CardEntity? card) =>
        words == Mark || (card is not null && Normalise(words, card) == Mark);

    private static IEnumerable<(string Name, bool BeforeATitle)> Names(CardEntity card)
    {
        var typeLine = card.TypeLine ?? string.Empty;
        var types = typeLine.Split(" // ");
        // Every name the card has, each with the type line of its own face where the row says which that is.
        var faces = new[] { (Name: card.Name, TypeLine: typeLine) }
            .Concat(card.Name.Split(" // ").Select((name, i) => (Name: name, TypeLine: i < types.Length ? types[i] : typeLine)))
            .Concat(card.Faces.Select(f => (Name: f.Name, TypeLine: f.TypeLine ?? string.Empty)));
        return faces.SelectMany(face => ShortForms(face.Name, face.TypeLine)).Where(n => n.Name.Length > 0).Distinct();
    }

    private static readonly string[] Titles = [" the ", " of "];

    /// <summary>
    /// A legendary card's text may use a shortened version of its name (CR 201.5c): the part before the comma ("Akroma" for
    /// "Akroma, Angel of Fury"), or, for a legendary creature or planeswalker with no comma, the part before its title ("Crovax"
    /// for "Crovax the Cursed", "Veldrane" for "Veldrane of Sengir"). A word that is a type of the game is none: "Scion" of a
    /// "Scion of ..." says the creature type (CR 205.3). A first name with no title after it ("Zurgo Helmsmasher") is not read:
    /// nothing in the name tells it from a rank or a type.
    /// </summary>
    private static IEnumerable<(string Name, bool BeforeATitle)> ShortForms(string name, string typeLine)
    {
        yield return (name, false);
        var comma = name.IndexOf(", ", StringComparison.Ordinal);
        if (comma > 0)
        {
            yield return (name[..comma], false);
            yield break;
        }

        var types = typeLine.Split('—')[0];
        if (!types.Contains("Legendary", StringComparison.Ordinal)
            || !types.Contains("Creature", StringComparison.Ordinal) && !types.Contains("Planeswalker", StringComparison.Ordinal)) yield break;
        var title = Titles.Select(t => name.IndexOf(t, StringComparison.Ordinal)).Where(i => i > 0).DefaultIfEmpty(-1).Min();
        if (title < 0) yield break;
        var given = name[..title];
        // "Shang-Chi and the Ten Rings": what stands before "the" is not a name that ends there.
        if (given is "The" or "A" or "An" || given.EndsWith(" and", StringComparison.Ordinal) || IsATypeWord(given)) yield break;
        yield return (given, true);
    }

    private static bool IsATypeWord(string word) =>
        Enum.GetNames<CardSubtype>().Contains(word, StringComparer.Ordinal)
        || Enum.GetNames<CardType>().Contains(word, StringComparer.Ordinal)
        || Enum.GetNames<CardSupertype>().Contains(word, StringComparer.Ordinal);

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
