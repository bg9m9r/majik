using System.Text;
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

    private static readonly Regex NameContinuation = new(@"^ (?:(?:the|of) )?\p{Lu}", RegexOptions.CultureInvariant);
    private static readonly Regex TypeModifier = new(
        @"\b(?:a|an|another|each|all|every|any|other|target) $", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex TypeNoun = new(
        @"^ (?:artifacts?|battles?|cards?|creatures?|enchantments?|lands?|permanents?|planeswalkers?|spells?|tokens?)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex AbilityWord = new(@"^[^{}:.,\r\n""—]+ — ", RegexOptions.CultureInvariant);

    /// <summary>Mark the name tokens that refer to this source (CR 201.5c).
    /// An explicit name choice, a type phrase and an ability word keep their spelling.</summary>
    public static string Normalise(string line, CardEntity card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var references = Names(card).OrderByDescending(n => n.Name.Length).ToArray();
        StringBuilder? marked = null;
        var end = 0;
        for (var start = 0; start < line.Length; start++)
        {
            if (start > 0 && IsNameCharacter(line[start - 1])) continue;
            foreach (var (name, shortened) in references)
            {
                if (!line.AsSpan(start).StartsWith(name, StringComparison.Ordinal)) continue;
                var after = start + name.Length;
                if (after < line.Length && IsNameCharacter(line[after])) continue;
                if (IsSourceRole(line, start, after, name, shortened))
                {
                    marked ??= new StringBuilder(line.Length);
                    marked.Append(line, end, start - end).Append(Mark);
                    end = after;
                }

                // A complete name takes precedence over its short form, even in another role.
                start = after - 1;
                break;
            }
        }

        var text = marked?.Append(line, end, line.Length - end).ToString() ?? line;
        if (!text.Contains("this ", StringComparison.OrdinalIgnoreCase)) return text;
        var words = string.Join('|', Nouns(card).Select(Regex.Escape));
        return Regex.Replace(text, $@"\b[Tt]his (?:{words})\b", Mark, RegexOptions.CultureInvariant);
    }

    private static bool IsNameCharacter(char c) => char.IsLetterOrDigit(c);

    private static bool IsSourceRole(string text, int start, int end, string name, bool shortened)
    {
        var before = text.AsSpan(0, start);
        var after = text.AsSpan(end);
        if (before.EndsWith("named ", StringComparison.OrdinalIgnoreCase)) return false;
        if (shortened && NameContinuation.IsMatch(after)) return false;
        if (IsATypeWord(name) && (TypeModifier.IsMatch(before) || TypeNoun.IsMatch(after))) return false;

        // CR 207.2c: an ability word labels the paragraph; it is outside the ability's
        // instruction, even when the label includes the source's name.
        var lineStart = before.LastIndexOf('\n') + 1;
        foreach (var label in AbilityWord.EnumerateMatches(text.AsSpan(lineStart)))
            if (start < lineStart + label.Length) return false;
        return true;
    }

    /// <summary>Recognise only a complete reference to this card (CR 201.5, 700.7).</summary>
    public static bool IsWholeReference(string words, CardEntity? card) =>
        words == Mark || (card is not null && Normalise(words, card) == Mark);

    private static IEnumerable<(string Name, bool Shortened)> Names(CardEntity card)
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
    /// for "Crovax the Cursed", "Veldrane" for "Veldrane of Sengir"). A name that is also a subtype is read according to its role
    /// (CR 205.3). A first name with no title after it ("Zurgo Helmsmasher") is not read:
    /// nothing in the name tells it from a rank or a type.
    /// </summary>
    private static IEnumerable<(string Name, bool Shortened)> ShortForms(string name, string typeLine)
    {
        yield return (name, false);
        var comma = name.IndexOf(", ", StringComparison.Ordinal);
        if (comma > 0)
        {
            yield return (name[..comma], true);
            yield break;
        }

        var types = typeLine.Split('—')[0];
        if (!types.Contains("Legendary", StringComparison.Ordinal)
            || !types.Contains("Creature", StringComparison.Ordinal) && !types.Contains("Planeswalker", StringComparison.Ordinal)) yield break;
        var title = Titles.Select(t => name.IndexOf(t, StringComparison.Ordinal)).Where(i => i > 0).DefaultIfEmpty(-1).Min();
        if (title < 0) yield break;
        var given = name[..title];
        // "Shang-Chi and the Ten Rings": what stands before "the" is not a name that ends there.
        if (given is "The" or "A" or "An" || given.EndsWith(" and", StringComparison.Ordinal)) yield break;
        yield return (given, true);
    }

    private static bool IsATypeWord(string word) =>
        Enum.TryParse<CardSubtype>(word, out _) || Enum.TryParse<CardType>(word, out _) || Enum.TryParse<CardSupertype>(word, out _);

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
