using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>"You choose a [filter] card from it": the resolving controller
/// picks from the revealed hand (or the cards the effect names). Call it
/// while the hand is still revealed. #3795 — asked through
/// <see cref="Majik.Core.Zones.RevealAndChoose.ChooseAmongRevealedAsync"/>,
/// which shows the chooser the whole hand and the cards they may choose.</summary>
internal static class HandChoice
{
    private const string Label = "Choose a card from the revealed hand";

    /// <summary>A mandatory choice: no agent, a decline or a pick outside the
    /// eligible cards falls back to the first eligible card.</summary>
    public static Task<ICard?> ChooseAsync(ResolutionContext ctx, Player handOwner, Func<ICard, bool> eligible) =>
        ChooseAmongAsync(ctx, handOwner, handOwner.Zones.Hand.GetCards().Where(eligible).ToList(), optional: false);

    /// <summary>Choose one of <paramref name="cards"/>. When
    /// <paramref name="optional"/> ("you may choose", CR 608.2d) a decline
    /// returns null; otherwise a decline or a pick outside the cards takes the
    /// first card. With no agent the first card is taken.</summary>
    public static async Task<ICard?> ChooseAmongAsync(
        ResolutionContext ctx, Player handOwner, IReadOnlyList<ICard> cards, bool optional) =>
        await Majik.Core.Zones.RevealAndChoose.ChooseAmongRevealedAsync(
            ctx, ctx.Controller, handOwner.Zones.Hand.GetCards().Concat(cards).Distinct().ToList(), cards, optional, Label).ConfigureAwait(false);
}
/// <summary>
/// The card qualifier of a hand-reveal spell's "you choose a [filter] card
/// from it [tail]" (CR 205 card types, supertypes and subtypes). The filter is
/// a list joined by commas (every word must hold: "noncreature, nonland") or
/// by "or" (any word: "creature or planeswalker"); a word may be negated with
/// "non". The tail may add "with mana value N or less|greater" (CR 202.3).
/// </summary>
internal static class HandCardFilter
{
    private static readonly Regex ManaValueTail = new(
        @"^with\s+mana\s+value\s+(?<n>\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+or\s+(?<dir>less|greater)$",
        RegexOptions.IgnoreCase);

    /// <summary>The predicate for <paramref name="filter"/> plus an optional
    /// mana-value <paramref name="tail"/>, or null when a word is not
    /// understood (the template then does not bind).</summary>
    public static Func<ICard, bool>? Parse(string filter, string tail = "")
    {
        var words = Predicate(filter.Trim());
        if (words is null) return null;
        tail = tail.Trim();
        if (tail.Length == 0) return words;
        var m = ManaValueTail.Match(tail);
        if (!m.Success) return null;
        var n = SpellTemplateHelpers.WordToInt(m.Groups["n"].Value);
        var less = m.Groups["dir"].Value.Equals("less", StringComparison.OrdinalIgnoreCase);
        return c => words(c) && (less ? ManaValue(c) <= n : ManaValue(c) >= n);
    }

    /// <summary>True when the qualifier is understood.</summary>
    public static bool IsSupported(string filter, string tail = "") => Parse(filter, tail) is not null;

    private static int ManaValue(ICard c) => c is Card card ? card.ManaCostValue.TotalValue : 0;

    private static Func<ICard, bool>? Predicate(string filter)
    {
        if (filter.Length == 0) return _ => true;
        var any = Regex.IsMatch(filter, @"\s+or\s+", RegexOptions.IgnoreCase);
        var parts = Regex.Split(filter, any ? @"\s*,\s*|\s+or\s+" : @"\s*,\s*", RegexOptions.IgnoreCase)
            .Where(p => p.Length > 0)
            .Select(Word)
            .ToList();
        if (parts.Count == 0 || parts.Any(p => p is null)) return null;
        var preds = parts.Select(p => p!).ToList();
        return any ? c => preds.Any(p => p(c)) : c => preds.All(p => p(c));
    }

    private static Func<ICard, bool>? Word(string word)
    {
        word = word.Trim().ToLowerInvariant();
        if (word.StartsWith("non", StringComparison.Ordinal)
            && Single(word.Substring(3).TrimStart('-')) is { } negated)
            return c => !negated(c);
        return Single(word);
    }

    private static Func<ICard, bool>? Single(string word)
    {
        // CR 310 — battles: the engine has no battle cards, so none qualify.
        if (word == "battle") return _ => false;
        if (word == "kindred") word = "tribal";
        if (Enum.TryParse<CardType>(word, ignoreCase: true, out var type)) return c => c.HasType(type);
        if (Enum.TryParse<CardSupertype>(word, ignoreCase: true, out var super)) return c => c.HasSupertype(super);
        if (Enum.TryParse<CardSubtype>(word, ignoreCase: true, out var sub)) return c => c.HasSubtype(sub);
        return null;
    }
}
