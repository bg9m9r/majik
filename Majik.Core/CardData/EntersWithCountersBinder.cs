using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Zones;
using static Majik.Core.CardData.SpellTemplates.SpellTemplateHelpers;

namespace Majik.Core.CardData;

/// <summary>
/// #4050 — "[this permanent] enters [tapped] with N [kind] counters on it" is a
/// replacement effect (CR 122.6, 614.1c): the permanent enters with the
/// counters already on it, and no player gets priority while it has none. This
/// binder reads the clause off the oracle text and registers an
/// <see cref="EntersWithCountersReplacement"/> for it, for every counter kind
/// (+1/+1, -1/-1, charge, mining, time, stun, wish, …). It is the one place
/// such counters come from: no factory adds them in an enters trigger, which
/// would leave a window with none (Chalice of the Void answered at zero
/// counters; a 0/0 dying to CR 704.5f first). Guarded by
/// <c>EntersWithCountersGuardTests</c>.
///
/// Counts:
///   * a fixed number ("a", "two", "3");
///   * "X" — the value chosen for X as the spell was cast, when it enters from
///     the stack as it resolves; any other entry has X = 0 (CR 107.3m);
///   * Sunburst — one counter for each colour of mana spent to cast it, +1/+1
///     if it enters as a creature and charge otherwise (CR 702.44a); none when
///     it was not cast (CR 702.44b);
///   * "N -1/-1 counters on it if you cast it from your hand" (Patched
///     Plaything) — only when <see cref="Card.WasCastFromHand"/> is set.
///
/// Clauses whose count depends on something else ("for each …", "if …",
/// Bloodthirst, Impending, "an additional counter") are left to their own
/// mechanisms (<see cref="BloodthirstReplacement"/>, the card's factory).
/// </summary>
public static class EntersWithCountersBinder
{
    // "<subject> enters [the battlefield] [tapped] [and] with <n> <kind> counter(s) on it"
    private static readonly Regex Clause = new(
        @"\benters\s+(?:the\s+battlefield\s+)?(?:tapped\s+)?(?:and\s+)?with\s+(?<n>an?|one|two|three|four|five|six|seven|eight|nine|ten|\d+|X)\s+(?<kind>[+-]1/[+-]1|[a-z]+)\s+counters?\s+on\s+(?:it|this\s+\w+)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // CR 702.138c — "This creature escapes with <n> <kind> counter(s) on it."
    private static readonly Regex EscapesWith = new(
        @"\bescapes\s+with\s+(?<n>an?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|\d+)\s+(?<kind>[+-]1/[+-]1|[a-z]+)\s+counters?\s+on\s+(?:it|this\s+\w+)(?<instead>\s+instead)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FromHand = new(
        @"\bif\s+you\s+cast\s+it\s+from\s+your\s+hand\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Conditional = new(
        @"\bfor\s+each\b|\bif\b|\bunless\b|\bwhere\b|\bas\s+long\s+as\b|\bexcept\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Sunburst = new(
        @"^\s*Sunburst\b", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);

    public static bool Bind(ICard card, CardEntity entity, ReplacementBus replacements)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (entity == null) throw new ArgumentNullException(nameof(entity));
        if (replacements == null) throw new ArgumentNullException(nameof(replacements));

        var text = entity.OracleText ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var self = card as Card;
        var bound = false;

        // CR 702.44a — Sunburst. Its reminder text ("for each color of mana
        // spent to cast it") is the count; the kind is decided as it enters.
        if (Sunburst.IsMatch(text))
        {
            replacements.Register(Majik.Core.Keywords.SunburstFactory.Replacement(card));
            bound = true;
        }

        // CR 702.138c — "escapes with N counters": the permanent enters with
        // them when the spell it was escaped (cast from a graveyard for its
        // escape cost, CR 702.138b). "It escapes with twelve ... instead"
        // (Polukranos, Unchained) replaces the count it otherwise enters with.
        foreach (Match m in EscapesWith.Matches(text))
        {
            var n = EscapeCount(m.Groups["n"].Value);
            if (n <= 0) continue;
            var kind = KindOf(m.Groups["kind"].Value);
            if (m.Groups["instead"].Success)
            {
                var usual = Clause.Matches(text).Cast<Match>()
                    .Where(c => KindOf(c.Groups["kind"].Value).Equals(kind) && IsAboutItself(text, c, card.Name))
                    .Select(c => WordToInt(c.Groups["n"].Value)).FirstOrDefault();
                n -= Math.Max(0, usual);
                if (n <= 0) continue;
            }
            replacements.Register(EntersWithCountersReplacement.WhenEscaped(card, kind, n));
            bound = true;
        }

        foreach (Match m in Clause.Matches(text))
        {
            var sentence = SentenceOf(text, m);
            if (!IsAboutItself(text, m, card.Name)) continue;

            var kind = KindOf(m.Groups["kind"].Value);
            var nWord = m.Groups["n"].Value;
            var isX = nWord.Equals("X", StringComparison.OrdinalIgnoreCase);

            // CR 614.1c — "if you cast it from your hand" (Patched Plaything):
            // a fixed count, only for an entry of the spell cast from its owner's
            // hand (a blink, copy or other cast leaves the stamp clear, CR 113.5).
            var after = text.Substring(m.Index + m.Length, SentenceEnd(text, m) - (m.Index + m.Length));
            if (FromHand.IsMatch(after) && !isX)
            {
                var n = WordToInt(nWord);
                if (n <= 0) continue;
                replacements.Register(new EntersWithCountersReplacement(
                    card, kind, () => self?.WasCastFromHand == true ? n : 0));
                bound = true;
                continue;
            }

            // A count that depends on something else (for each / if / unless …),
            // and Sunburst's reminder text, belong to their own mechanisms.
            if (Conditional.IsMatch(sentence)) continue;
            if (Sunburst.IsMatch(sentence)) continue;

            if (isX)
            {
                // CR 614.1d — a factory that wires its own X-counter mechanism
                // keeps it; registering here would double the counters.
                if (self?.SelfManagesEntersWithCounters == true) continue;
                // CR 107.3m — X is the value chosen as the spell was cast when it
                // enters from the stack; any other entry has X = 0.
                replacements.Register(new EntersWithCountersReplacement(
                    card,
                    _ => kind,
                    intent => intent.FromZone == ZoneType.Stack ? self?.PendingCastX ?? 0 : 0));
                bound = true;
                continue;
            }

            var fixedN = WordToInt(nWord);
            if (fixedN <= 0) continue;
            replacements.Register(new EntersWithCountersReplacement(card, kind, fixedN));
            bound = true;
        }

        return bound;
    }

    private static int EscapeCount(string word) => word.ToLowerInvariant() switch
    {
        "eleven" => 11,
        "twelve" => 12,
        _ => WordToInt(word),
    };

    /// <summary>The counter kind a clause names ("charge" -> Charge).</summary>
    public static CounterType KindOf(string word) => word switch
    {
        "+1/+1" => CounterType.PlusOnePlusOne,
        "-1/-1" => CounterType.MinusOneMinusOne,
        _ => new CounterType(char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()),
    };

    // Subjects that name another permanent ("that creature", "each other
    // creature you control", "target creature", "a creature", "the copy", …):
    // the clause is then not about this card's own entry.
    private static readonly Regex OtherSubject = new(
        @"^(?:that|those|each|another|other|target|a|an|any|all|the|creatures?|tokens?|if|when|whenever|as)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // The clause's subject is the permanent itself: "This <type>", "It", its
    // name — anything that does not name another permanent.
    private static bool IsAboutItself(string text, Match m, string? name)
    {
        var start = SentenceStart(text, m);
        var subject = text[start..m.Index].Trim();
        if (subject.Length == 0) return false;
        // Its own name ("The Goose Mother", "Mimeoplasm" for "Mimeoplasm,
        // Revered One") even when the name starts like another reference.
        if (!string.IsNullOrEmpty(name))
        {
            var front = name.Split(" // ")[0];
            if (subject.Equals(front, StringComparison.OrdinalIgnoreCase)
                || subject.Equals(front.Split(',')[0], StringComparison.OrdinalIgnoreCase)) return true;
        }
        return !OtherSubject.IsMatch(subject);
    }

    private static bool IsBoundary(char c) => c is '.' or '!' or '?' or '\n' or '\r' or '(' or ')';

    private static int SentenceStart(string text, Match m)
    {
        var start = m.Index;
        while (start > 0 && !IsBoundary(text[start - 1])) start--;
        return start;
    }

    private static int SentenceEnd(string text, Match m)
    {
        var end = m.Index + m.Length;
        while (end < text.Length && !IsBoundary(text[end])) end++;
        return end;
    }

    // The sentence that carries the clause, bounded by sentence terminators and
    // reminder-text parentheses, so an unrelated "for each" or "if" in another
    // ability of the same card (Hangarback Walker's dies clause) does not
    // disqualify a plain clause.
    private static string SentenceOf(string text, Match m)
    {
        var start = SentenceStart(text, m);
        return text[start..SentenceEnd(text, m)];
    }
}
