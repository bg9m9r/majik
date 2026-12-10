using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>What the whole-line families share when they read a line: the line without reminder text, the
/// kinds of card a line is read on, and the printed forms of numbers, articles and mana.</summary>
public static class LineText
{
    private static readonly Regex Reminder = new(@"\s*\([^()]*\)", RegexOptions.CultureInvariant);

    private static readonly string[] NumberWords = ["zero", "one", "two", "three", "four", "five"];

    /// <summary>The line without its reminder text, which is not rules text (CR 207.2).</summary>
    public static string Bare(string text) => Reminder.Replace(text, "").Trim();

    /// <summary>Whether the card has one face (no split, adventure, transforming or modal card).</summary>
    public static bool HasOneFace(CardEntity card) => !card.TypeLine.Contains("//", StringComparison.Ordinal);

    /// <summary>Whether the card's type line, before the dash, names the card type.</summary>
    public static bool IsA(CardEntity card, string cardType) =>
        card.TypeLine.Split('—')[0].Contains(cardType, StringComparison.Ordinal);

    /// <summary>An instant or sorcery card with one face and one printed line: that line is all the spell does as
    /// it resolves.</summary>
    public static bool IsInstantOrSorcery(CardEntity card) =>
        HasOneFace(card) && (IsA(card, "Instant") || IsA(card, "Sorcery")) && PrintedLines.Of(card).Count(l => l.Number > 0) == 1;

    /// <summary>The name of a number the families read, 0 to 5 ("two"); null outside them.</summary>
    public static string? NumberWord(int n) => n >= 0 && n < NumberWords.Length ? NumberWords[n] : null;

    /// <summary>The number a word names, 0 to 5; -1 for another word.</summary>
    public static int NumberOf(string word) => Array.IndexOf(NumberWords, word);

    /// <summary>"a" or "an" before a word that begins with a vowel sound (the card types and land types the families name).</summary>
    public static string Article(string word) => "AEIOUaeiou".Contains(word[0]) ? "an" : "a";

    /// <summary>"{U}{B}" for "UB": each character a symbol.</summary>
    public static string Symbols(string mana) => string.Concat(mana.Select(c => "{" + c + "}"));

    /// <summary>"UB" for "{U}{B}".</summary>
    public static string Letters(string symbols) => symbols.Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);

    /// <summary>Whether <paramref name="rendered"/> (with <c>~</c> for the card's own name) is the printed
    /// <paramref name="line"/> of <paramref name="card"/>: the name is the whole name or what stands before its comma.</summary>
    public static bool Prints(string rendered, string line, CardEntity? card) =>
        rendered == line
        || (card is not null && rendered.Contains('~', StringComparison.Ordinal)
            && (rendered.Replace("~", card.Name, StringComparison.Ordinal) == line
                || rendered.Replace("~", card.Name.Split(',')[0], StringComparison.Ordinal) == line));
}
