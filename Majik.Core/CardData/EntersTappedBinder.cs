using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;

namespace Majik.Core.CardData;

/// <summary>
/// CR 614.1c — unconditional ETB-tapped binder. Detects oracle text of the
/// form "[Card] enters tapped." (with or without "the battlefield") and
/// registers an <see cref="EntersTappedReplacement"/> on the supplied
/// <see cref="ReplacementBus"/>.
///
/// Conditional variants — "enters tapped unless …", "you may pay 2 life. If
/// you don't, it enters tapped" — are NOT matched here. The shock-land
/// variant has its own binder (<see cref="ShockLandBinder"/>); slow lands
/// and other conditional clauses await dedicated binders.
/// </summary>
public static class EntersTappedBinder
{
    // Matches "<anything> enters tapped." or "<anything> enters the battlefield tapped.",
    // and "enters tapped [and] with N counters" (#4050: Vivid lands, Sphere of the
    // Suns, Sleep-Cursed Faerie; the counters come from EntersWithCountersBinder)
    // as a sentence (preceded by start-of-string or period). The leading clause
    // captures the card-name / "this permanent" / "~" form — we don't anchor on
    // the actual name so the binder works for any card whose first applicable
    // sentence asserts an unconditional ETB-tapped.
    private static readonly Regex EntersTappedSentence = new(
        @"(?:^|\.)\s*[^.]*?\benters\s+(?:the\s+battlefield\s+)?tapped\s*(?:\.|(?:and\s+)?with\b)",
        RegexOptions.IgnoreCase);

    // #4031 — a qualifier makes the enters-tapped SENTENCE conditional
    // ("enters tapped unless …", "If you don't, it enters tapped.", "If you
    // control two or more other lands, it enters tapped."): a more specific
    // binder owns it. It is read in that sentence only, never across the whole
    // text: Transguild Promenade's "sacrifice it unless you pay {1}" does not
    // make its "This land enters tapped." conditional.
    private static readonly Regex ConditionalQualifier = new(
        @"\b(?:unless|may|if)\b",
        RegexOptions.IgnoreCase);

    private static readonly Regex SentenceEnd = new(@"(?<=\.)\s+");
    private static readonly Regex Reminder = new(@"\([^)]*\)");

    /// <summary>Whether <paramref name="oracleText"/> has a sentence that says
    /// it enters tapped with no condition (CR 614.1c).</summary>
    public static bool HasUnconditionalEntersTapped(string? oracleText)
    {
        if (string.IsNullOrWhiteSpace(oracleText)) return false;
        foreach (var line in oracleText.Split('\n'))
        {
            foreach (var sentence in SentenceEnd.Split(Reminder.Replace(line, "").Trim()))
            {
                var m = EntersTappedSentence.Match(sentence);
                if (m.Success && !ConditionalQualifier.IsMatch(sentence)) return true;
            }
        }
        return false;
    }

    public static bool Bind(ICard card, CardEntity entity, ReplacementBus replacements)
    {
        if (card == null) throw new ArgumentNullException(nameof(card));
        if (entity == null) throw new ArgumentNullException(nameof(entity));
        if (replacements == null) throw new ArgumentNullException(nameof(replacements));

        if (!HasUnconditionalEntersTapped(entity.OracleText)) return false;

        replacements.Register(new EntersTappedReplacement(card));
        return true;
    }
}
