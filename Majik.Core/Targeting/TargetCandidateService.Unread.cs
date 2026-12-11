using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Majik.Core.Cards.Types;

namespace Majik.Core.Targeting;

public static partial class TargetCandidateService
{
    /// <summary>Phrases the reader applies, removed before the leftover words
    /// are checked (#4369). Lazy: the riders' patterns live in the other
    /// parts of this class, whose static fields initialise in file order.</summary>
    private static readonly Lazy<Regex[]> ReadPhrases = new(() => new[]
    {
        // A parenthetical is a prompt label ("(destination)"), not a rider.
        new Regex(@"\([^)]*\)", RegexOptions.CultureInvariant),
        new Regex(@"\bwith another aura attached to it\b", RegexOptions.CultureInvariant),
        PowerToughnessWith,
        PowerSlashToughness,
        CardManaValue,
        ManaValueRider,
        KeywordRider,
        CounterWith,
        new Regex(@"\b(?:you don't control|you do not control|an opponent controls|your opponents control|opponents control|you control)\b", RegexOptions.CultureInvariant),
        new Regex(@"\b(?:in |from )?(?:your|an opponent's|opponents'|a|target player's|that player's)? ?graveyards?\b", RegexOptions.CultureInvariant),
        new Regex(@"\bwith a kicker ability\b", RegexOptions.CultureInvariant),
        new Regex(@"\bwith a single target\b", RegexOptions.CultureInvariant),
        new Regex(@"\bthat's\b", RegexOptions.CultureInvariant),
        new Regex(@"\bno target\b", RegexOptions.CultureInvariant),
    });

    /// <summary>A card type on a spell target ("sorcery spell", "nonartifact
    /// spell"); read only when <see cref="SpellTypes"/> or
    /// <see cref="NonSpellType"/> applies it.</summary>
    private static readonly Regex SpellTypeWord = new(
        @"\b(?:non-?)?(?:artifact|enchantment|instant|sorcery|planeswalker|battle|kindred)\s+spells?\b",
        RegexOptions.CultureInvariant);

    private static readonly HashSet<string> NeutralWords = new(StringComparer.Ordinal)
    {
        "target", "targets", "up", "to", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
        "ten", "x", "any", "number", "of", "a", "an", "the", "or", "and", "and/or", "other", "another",
        "card", "cards", "spell", "spells", "permanent", "permanents", "creature", "creatures", "player", "players",
        "opponent", "opponents", "planeswalker", "planeswalkers", "artifact", "artifacts", "enchantment",
        "enchantments", "land", "lands", "battle", "battles", "instant", "instants", "sorcery", "sorceries",
        "ability", "abilities", "activated", "triggered", "kindred",
        "legendary", "basic", "monocolored", "multicolored", "colorless", "white", "blue", "black", "red", "green",
        "graveyard", "graveyards", "token", "tokens",
        // State and grouping riders (MeetsStateRiders).
        "modified", "noncommander", "snow", "tapped", "untapped", "attacking", "blocking", "face-down", "historic", "outlaw", "non-outlaw", "nonoutlaw",
    };

    /// <summary>
    /// #4369 — CR 115.1 / 601.2c: the words of a target description that
    /// restrict the target but that <see cref="GatherCandidates"/> does not
    /// apply, joined by spaces; null when every word is read. A request with
    /// no candidate pool and no gatherer is offered exactly what the reader
    /// applies, so an unread restriction ("power or toughness 1 or less" before
    /// #4369) offers targets the card cannot take. The class guard
    /// (<c>TextOnlyTargetRestrictionGuardTests</c>) holds every such request
    /// of every implemented card to it.
    /// </summary>
    public static string? UnreadRestriction(string? description)
    {
        var d = (description ?? string.Empty).ToLowerInvariant().Trim();
        if (d.Length == 0) return null;
        if (Classify(d) == TargetCategory.None)
            return d.Contains("target") ? $"(no category) {d}" : null;

        // #4908 — a list of permanents is read alternative by alternative.
        if (Classify(d) == TargetCategory.PermanentTypes)
        {
            var unread = PermanentAlternatives(d)!.Select(UnreadRestriction).OfType<string>().ToList();
            return unread.Count == 0 ? null : string.Join(" / ", unread);
        }

        var left = new List<string>();
        if (UnreadInAList(d) is { } inAList) left.Add(inAList);
        if (SpellTypeWord.IsMatch(d) && SpellTypes(d) is null && NonSpellType(d) is null) left.Add("(spell type)");
        foreach (var rx in ReadPhrases.Value) d = rx.Replace(d, " ");
        left.AddRange(Word.Matches(d).Select(m => m.Value)
            .Where(w => !NeutralWords.Contains(w) && !IsReadTypeWord(w)));
        return left.Count == 0 ? null : string.Join(' ', left);
    }

    /// <summary>A type word the characteristic riders read: a subtype
    /// ("Goblin", "Aura"), and a "non" exclusion of a colour, card type,
    /// supertype, subtype or token (CR 105.2, 205).</summary>
    private static bool IsReadTypeWord(string w)
    {
        var bare = w.StartsWith("non", StringComparison.Ordinal) && w.Length > 3 ? StripNon(w) : w;
        if (!ReferenceEquals(bare, w) && (ColorWords.Contains(bare) || bare == "token")) return true;
        var singular = bare.EndsWith('s') ? bare[..^1] : bare;
        foreach (var candidate in new[] { bare.Replace("-", ""), singular.Replace("-", "") })
        {
            if (Enum.TryParse<CardSubtype>(candidate, ignoreCase: true, out _)) return true;
            if (!ReferenceEquals(bare, w) && (Enum.TryParse<CardType>(candidate, ignoreCase: true, out _)
                || Enum.TryParse<CardSupertype>(candidate, ignoreCase: true, out _))) return true;
        }
        return false;
    }
}
