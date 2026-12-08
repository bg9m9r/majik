using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Majik.Core.Cards.Types;

namespace Majik.Core.Targeting;

public static partial class TargetCandidateService
{
    /// <summary>What joins two alternatives of a list: a comma, or "or" / "and/or"
    /// (with or without a comma before it).</summary>
    private static readonly Regex ListSeparator = new(
        @"\s*,\s*(?:(?:or|and/or)\s+)?|\s+(?:or|and/or)\s+", RegexOptions.CultureInvariant);

    private static readonly Regex ControllerSuffix = new(
        @"\s*\b(you control|you don't control|you do not control|an opponent controls|your opponents control|opponents control)\s*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex LeadingQuantifier = new(
        @"^(?:(?:each\s+of\s+)?(?:up\s+to\s+)?(?:any\s+number\s+of|one|two|three|four|five|six|seven|eight|nine|ten|x|\d+)\s+)?(?:(?:another|other)\s+)?(?:targets?\s+)?(?:(?:another|other)\s+)?",
        RegexOptions.CultureInvariant);

    private static readonly string[] PermanentTypeWords = { "artifact", "creature", "enchantment", "land", "planeswalker" };

    private static string Singular(string w) => w.EndsWith('s') && w.Length > 1 ? w[..^1] : w;

    private static bool IsPermanentTypeWord(string w) => PermanentTypeWords.Contains(Singular(w));

    private static bool IsCardTypeWord(string w) =>
        IsPermanentTypeWord(w) || Singular(w) is "instant" or "sorcery" or "kindred" || w == "sorceries";

    private static bool IsSubtypeWord(string w) =>
        !w.StartsWith("non", StringComparison.Ordinal)
        && (Enum.TryParse<CardSubtype>(w.Replace("-", ""), ignoreCase: true, out _)
            || Enum.TryParse<CardSubtype>(Singular(w).Replace("-", ""), ignoreCase: true, out _));

    /// <summary>A word that says what an alternative is: a card type, a
    /// subtype, "permanent" or "token". The other words of an alternative
    /// describe it ("nonblack", "tapped", "legendary").</summary>
    private static bool IsHeadWord(string w) =>
        IsPermanentTypeWord(w) || Singular(w) is "permanent" or "token" || IsSubtypeWord(w);

    /// <summary>
    /// #4908 — CR 115.1 / 205.2a / 205.4b: the alternatives of a target phrase
    /// that lists permanents ("artifact, creature, or enchantment", "creature
    /// or Vehicle", "land or nonblack creature", "attacking or blocking
    /// creature"), each as a phrase of its own. An object is a legal target
    /// when it is a legal target of one of them, so the words of an
    /// alternative restrict that alternative only:
    /// <list type="bullet">
    /// <item>a describing word before a comma belongs to what follows
    /// ("nonartifact, nonblack creature" is one alternative);</item>
    /// <item>a describing word before "or" shares the noun after it
    /// ("attacking or blocking creature", "black or red permanent");</item>
    /// <item>"you control" / "an opponent controls" after the last alternative
    /// holds for all of them, unless each states its own;</item>
    /// <item>what follows the noun phrase ("with mana value 3 or less") holds
    /// for all of them, except a keyword rider, which belongs to the word it
    /// follows ("artifact, enchantment, or creature with flying");</item>
    /// <item>"battle" names a type no object of the engine has.</item>
    /// </list>
    /// Null when the phrase is not such a list: one alternative ("artifact
    /// creature", which is both types at once), or a list that names a player,
    /// a spell, an ability or a card, which the categories read.
    /// </summary>
    internal static IReadOnlyList<string>? PermanentAlternatives(string? description)
    {
        var d = Regex.Replace((description ?? string.Empty).ToLowerInvariant(), @"\([^)]*\)", " ").Trim();
        var phrase = ListedPhrase(d);
        if (phrase.Contains("player") || phrase.Contains("spell") || phrase.Contains("card")
            || phrase.Contains("graveyard") || phrase.Contains("abilit") || NamesOpponent(phrase)
            || NamesAnyTarget(phrase)) return null;
        var tail = d[Math.Min(phrase.Length, d.Length)..];

        var parts = new List<string>();
        var orBefore = new List<bool>(); // whether "or" joined this part to the one before it
        var at = 0;
        foreach (Match sep in ListSeparator.Matches(phrase))
        {
            parts.Add(phrase[at..sep.Index]);
            orBefore.Add(sep.Value.Contains("or", StringComparison.Ordinal));
            at = sep.Index + sep.Length;
        }
        parts.Add(phrase[at..]);
        if (parts.Count < 2) return null;

        // Each alternative's own words and its own controller, if it states one.
        var words = new List<List<string>>();
        var controllers = new List<string?>();
        foreach (var part in parts)
        {
            var p = part.Trim();
            string? controller = null;
            if (ControllerSuffix.Match(p) is { Success: true } c)
            {
                controller = c.Groups[1].Value;
                p = p[..c.Index];
            }
            p = LeadingQuantifier.Replace(p.Trim(), string.Empty);
            words.Add(Word.Matches(p).Select(m => m.Value).ToList());
            controllers.Add(controller);
        }
        if (words.Any(w => w.Count == 0)) return null;

        // "nonartifact, nonblack creature": before a comma, describing words
        // belong to the alternative that follows.
        for (var i = 0; i < words.Count - 1; i++)
        {
            if (words[i].Any(IsHeadWord) || orBefore[i] || controllers[i] is not null) continue;
            words[i + 1].InsertRange(0, words[i]);
            words.RemoveAt(i);
            controllers.RemoveAt(i);
            orBefore.RemoveAt(i);
            i--;
        }
        // "attacking or blocking creature": before "or", they share its noun.
        for (var i = words.Count - 2; i >= 0; i--)
        {
            if (words[i].Any(IsHeadWord)) continue;
            words[i].AddRange(words[i + 1].Where(IsHeadWord));
        }
        if (words.Count < 2) return null;

        // CR 109.5 — a controller stated once, after the last alternative, is
        // every alternative's; stated more than once, each is its own.
        var shared = controllers.Count(c => c is not null) == 1 && controllers[^1] is not null ? controllers[^1] : null;
        // A keyword rider belongs to the last alternative alone.
        var keywordTail = KeywordRider.IsMatch(words[^1].LastOrDefault(IsHeadWord) + tail);

        var alternatives = new List<string>();
        for (var i = 0; i < words.Count; i++)
        {
            // The engine has no battles: the alternative names nothing.
            if (words[i].Any(w => Singular(w) == "battle")) continue;
            var controller = shared ?? controllers[i];
            var own = keywordTail && i < words.Count - 1 ? string.Empty : tail;
            alternatives.Add("target " + string.Join(' ', words[i])
                + (controller is null ? string.Empty : " " + controller) + own);
        }
        return alternatives;
    }

    private static readonly Regex ThatIs = new(@"\s+that(?:'s|\s+is|\s+are)\b", RegexOptions.CultureInvariant);

    /// <summary>The part of a target's noun phrase that can be a list: "that's
    /// red or green" after it describes every alternative.</summary>
    private static string ListedPhrase(string d)
    {
        var phrase = TargetNounPhrase(d);
        return ThatIs.Match(phrase) is { Success: true } that ? phrase[..that.Index] : phrase;
    }

    /// <summary>
    /// #4908 — CR 205.2a: the card types one alternative names side by side
    /// ("artifact creature", "artifact land", "enchantment creature spell",
    /// "artifact creature card"): the object has every one of them. Null for a
    /// list, whose alternatives are read one by one.
    /// </summary>
    internal static IReadOnlyList<CardType>? TypesNamedTogether(string? description)
    {
        var phrase = ListedPhrase((description ?? string.Empty).ToLowerInvariant().Trim());
        if (ListSeparator.IsMatch(phrase)) return null;
        var types = Word.Matches(phrase).Select(m => m.Value)
            .Where(IsCardTypeWord)
            .Select(w => Enum.Parse<CardType>(w == "sorceries" ? "sorcery" : Singular(w), ignoreCase: true))
            .Distinct()
            .ToList();
        return types.Count == 0 ? null : types;
    }

    /// <summary>
    /// #4908 — the type words of a list that names a spell, a card or a player
    /// which the categories do not apply: an alternative with two types side
    /// by side ("artifact creature or enchantment spell"), or a describing word
    /// on a later alternative ("artifact or non-Aura enchantment card"), which
    /// would be applied to every alternative. Null when the list is read whole.
    /// </summary>
    private static string? UnreadInAList(string d)
    {
        var phrase = ListedPhrase(d);
        // Describing words with no noun of their own ("nonartifact, nonblack
        // creature", "attacking or blocking creature") are every alternative's.
        var parts = ListSeparator.Split(phrase).Select(p => p.Trim())
            .Where(p => Word.Matches(p).Any(m => IsHeadWord(m.Value) || IsCardTypeWord(m.Value)
                || Singular(m.Value) is "spell" or "card" or "player" or "opponent" or "ability" or "abilitie"))
            .ToList();
        if (parts.Count < 2) return null;
        for (var i = 0; i < parts.Count; i++)
        {
            var w = Word.Matches(parts[i]).Select(m => m.Value).ToList();
            if (w.Count(IsCardTypeWord) > 1) return $"(two types in a list) {parts[i]}";
            if (i == 0) continue;
            // A describing word on a later alternative is that alternative's
            // alone, unless the first states it too, or the others are
            // players and abilities, which have no characteristics to describe.
            var first = Word.Matches(parts[0]).Select(m => m.Value).ToList();
            var others = parts.Where((_, j) => j != i).ToList();
            if (others.All(o => o.Contains("abilit") || o.Contains("player") || o.Contains("opponent"))) continue;
            if (w.Any(x => Describes(x) && !first.Contains(x))) return $"(a word of one alternative) {parts[i]}";
        }
        return UnreadWithAPlayer(phrase, parts);
    }

    private static bool Describes(string w) =>
        (w.StartsWith("non", StringComparison.Ordinal) && w.Length > 3) || ColorWords.Contains(w)
        || w is "legendary" or "basic" or "tapped" or "untapped" or "attacking" or "blocking" or "token";

    /// <summary>A list that names a player is read as one of the pairs the
    /// categories know: creature and player, creature and planeswalker,
    /// player and planeswalker. Any other alternative ("permanent or player",
    /// "artifact or opponent") would be dropped.</summary>
    private static string? UnreadWithAPlayer(string phrase, List<string> parts)
    {
        if (!phrase.Contains("player") && !NamesOpponent(phrase)) return null;
        var heads = parts
            .Select(p => ControllerSuffix.Replace(p, string.Empty))
            .Select(p => Word.Matches(p).Select(m => Singular(m.Value)).LastOrDefault() ?? string.Empty)
            .ToList();
        return heads.Count == 2 && heads.All(h => h is "creature" or "planeswalker" or "player" or "opponent")
            ? null
            : $"(not read with a player) {string.Join(" / ", heads)}";
    }
}
