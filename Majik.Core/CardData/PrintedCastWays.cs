using System.Text.RegularExpressions;
using Majik.Core.CardData.Parsing;

namespace Majik.Core.CardData;

/// <summary>
/// #4847 — the rule behind <see cref="UnimplementedCards.CastWayKeywords"/>
/// and <see cref="UnimplementedCards.AbilityKeywords"/>: a card that prints
/// one of those keywords on a keyword line of its own (CR 702.1) has a way
/// to cast, or an ability in hand or graveyard, that is never offered, so it
/// is refused
/// (owner decision, 2026-12-07, #4825 and #4847). Nothing is listed by card
/// name: the rule reads the card data, so the next card printed with the
/// keyword is refused the day it joins the pool, and every card of a keyword
/// is playable again the day the keyword leaves the list.
/// <para>Text that gives a keyword to other cards ("creature spells you cast
/// have warp") is not a keyword line and is not read here.</para>
/// </summary>
internal static class PrintedCastWays
{
    // Every name a built card can carry, for the embedded pool's cards that
    // print a listed keyword.
    private static readonly Lazy<Dictionary<string, UnimplementedCards.Gap>> ByName = new(() => Names(
        EmbeddedCardRepository.Shared.Search(q: null, implementedOnly: false, limit: int.MaxValue)));

    /// <summary>The never-offered way to cast the card named
    /// <paramref name="name"/> prints, if any. Reads the embedded pool, so the
    /// pool's own load asks <see cref="Of(CardEntity)"/> instead.</summary>
    internal static UnimplementedCards.Gap? Of(string name) => ByName.Value.GetValueOrDefault(name);

    /// <summary>The never-offered way to cast <paramref name="row"/> prints,
    /// on the card or on any face of it.</summary>
    internal static UnimplementedCards.Gap? Of(CardEntity row)
    {
        if (In(row.OracleText) is { } onCard) return onCard;
        foreach (var face in row.Faces)
            if (In(face.OracleText) is { } onFace) return onFace;
        return null;
    }

    private static readonly Regex Reminder = new(@"\s*\([^()]*\)", RegexOptions.Compiled);

    // A line that opens with a listed keyword and its cost, in the shapes the
    // keyword-line reader does not take as a keyword line: text after the
    // cost ("Prototype {2}{R} — 3/2", "Disguise {4}. This cost is reduced
    // by ...", "Casualty X. The copy isn't legendary ...") or a quality
    // before it ("Emerge from artifact {6}{U}").
    private static readonly Lazy<Regex> LineOpeningWithACost = new(() => new Regex(
        "^(?<keyword>" + string.Join("|", UnimplementedCards.NeverOfferedKeywords.Select(k => Regex.Escape(k.Key))) + ")"
        + @"(?: (?:\d+|X)\b| ?—| (?:from \w+ )?\{)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline));

    private static UnimplementedCards.Gap? In(string? oracleText)
    {
        if (string.IsNullOrEmpty(oracleText)) return null;
        // #4986 — a hand or graveyard keyword ability with a cost that is not built.
        if (Majik.Core.Keywords.ZoneKeywords.UnbuiltLine(oracleText) is { } unbuilt)
            return new UnimplementedCards.Gap(UnimplementedCards.ZoneKeywordCostNotBuilt, unbuilt);
        if (!MentionsAKeyword(oracleText)) return null;
        foreach (var keyword in PrintedKeywordLines.Parse(oracleText))
            if (UnimplementedCards.TryGetKeywordItem(keyword.Name, out var issue))
                return new UnimplementedCards.Gap(issue, keyword.Name);
        if (LineOpeningWithACost.Value.Match(Reminder.Replace(oracleText, "")) is { Success: true } line)
        {
            var (name, item) = UnimplementedCards.NeverOfferedKeywords.First(k =>
                k.Key.Equals(line.Groups["keyword"].Value, StringComparison.OrdinalIgnoreCase));
            return new UnimplementedCards.Gap(item, name);
        }
        return null;
    }

    // Cheap test before the keyword-line parse: most cards name none of them.
    private static bool MentionsAKeyword(string oracleText)
    {
        foreach (var (keyword, _) in UnimplementedCards.NeverOfferedKeywords)
            if (oracleText.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static Dictionary<string, UnimplementedCards.Gap> Names(IReadOnlyList<CardEntity> pool)
    {
        var rowNames = pool.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<string, UnimplementedCards.Gap>(StringComparer.Ordinal);
        foreach (var card in pool)
        {
            if (Of(card) is { } gap) names[card.Name] = gap;
            // CR 712.3, 712.8a — a face is judged by what it prints: a built
            // card carries its front face's name, and a modal double-faced
            // card's back face is cast or played under its own. A face that is
            // also a card of its own stays that card.
            foreach (var face in card.Faces)
                if (!rowNames.Contains(face.Name) && In(face.OracleText) is { } onFace)
                    names.TryAdd(face.Name, onFace);
        }
        return names;
    }
}
