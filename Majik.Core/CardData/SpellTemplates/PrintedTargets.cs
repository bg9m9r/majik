using System.Text.RegularExpressions;
using Majik.Core.Game;

namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #4908 — CR 115.1 / 601.2c: a spell a template binds targets what its card
/// prints. A template reads the text with its own pattern and hands the target
/// reader a phrase ("target creature", "any target", "target permanent"); when
/// that phrase is not the card's ("target creature you control", "target
/// creature or planeswalker", "target artifact creature"), the spell would be
/// offered targets the card forbids, or denied ones it allows.
///
/// <para>A target requirement whose candidates are read from its phrase
/// (<see cref="Majik.Core.Targeting.TargetSpec.Target"/>) is printed when the
/// phrase occurs in the card's text and the text does not go on restricting it:
/// "target creature" is not printed by "target creature you control", by
/// "target creature or planeswalker" or by "target creature with flying". A
/// definition with a requirement that is not printed is not bound
/// (<see cref="SpellTemplateRegistry"/>), so the spell is refused: never read
/// wider or narrower than its card.</para>
///
/// <para>Requirements that bring their own candidates are not judged here:
/// the pool guard (<c>TargetTypesMatchPrintedTextGuardTests</c>) holds every
/// requirement of every playable card to the printed types.</para>
/// </summary>
internal static class PrintedTargets
{
    /// <summary>The words that go on restricting a target after its phrase.</summary>
    private static readonly Regex Continues = new(
        @"^\s*(?:,\s*(?:or|and/or)\b|,\s*(?:non-?)?(?:artifact|creature|enchantment|land|planeswalker|battle|instant|sorcery|kindred)"
        + @"|or\b|and/or\b|you control\b|you don't control\b|you do not control\b|an opponent controls\b|your opponents control\b"
        + @"|with\b|without\b|that(?:'s| is| are| has| have| was| were| shares?| didn't| doesn't| isn't| targets?| entered| dealt| attacked| blocked)\b"
        + @"|other than\b|named\b|not named\b|of the chosen\b|of your choice\b|whose\b|blocking\b|blocked\b|attacking\b"
        + @"|(?:in|from) (?:your|a|an|any|each|target|that|their|its) (?:opponent's |player's |owner's |single )?graveyards?\b|in exile\b"
        + @"|(?:cards?|spells?|tokens?|permanents?|artifacts?|creatures?|enchantments?|lands?|planeswalkers?|battles?|instants?|sorcery|sorceries|abilit(?:y|ies)|players?|opponents?)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

    /// <summary>The first target requirement of <paramref name="definition"/>,
    /// read from its phrase, that <paramref name="entity"/> does not print;
    /// null when there is none.</summary>
    public static string? Unprinted(CardEntity entity, SpellDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(definition);
        string? text = null;
        foreach (var request in definition.TargetRequests)
        {
            if (request.MaxTargets <= 0 || !request.ReadsItsPhrase) continue;
            text ??= PrintedText(entity);
            if (IsPrinted(text, request.Description)) continue;
            // A keyword's target is printed in its reminder text ("Support 2
            // (Put a +1/+1 counter on each of up to two target creatures.)").
            if (Reminder.Matches(AllText(entity)).Any(r => IsPrinted(r.Value.Trim('(', ')'), request.Description))) continue;
            return request.Description;
        }
        return null;
    }

    private static string PrintedText(CardEntity entity) => Reminder.Replace(AllText(entity), " ");

    private static string AllText(CardEntity entity) =>
        string.Join("\n", new[] { entity.OracleText }
            .Concat(entity.Faces.Select(f => f.OracleText))
            .Where(t => !string.IsNullOrEmpty(t))).Replace('’', '\'');

    /// <summary>Whether <paramref name="text"/> prints the target phrase
    /// <paramref name="phrase"/> and does not restrict it further.</summary>
    internal static bool IsPrinted(string text, string? phrase)
    {
        var d = Regex.Replace(Reminder.Replace(phrase ?? string.Empty, " ").Replace('’', '\''), @"\s+", " ").Trim();
        if (d.Length == 0) return false;
        // From the word "target": "up to two", "another" and "any number of"
        // count the targets and are not judged here. "Any target" and a bare
        // "targets" ("one or two targets") are their own phrases (CR 115.4).
        var at = Regex.Match(d, @"\b(?:any (?:other )?target\b|targets?\b(?=\s+\S))", RegexOptions.IgnoreCase);
        if (at.Success) d = d[at.Index..];
        else if (!Regex.IsMatch(d, @"\btargets\s*$", RegexOptions.IgnoreCase)) return false;

        // CR 115.4 — "one, two, or three targets", "each of two targets": each
        // is any target.
        if (Regex.IsMatch(d, @"^any target$", RegexOptions.IgnoreCase))
            foreach (Match m in Regex.Matches(text, @"\b(?:one|two|three|four|five|six|x|\d+|any number of)\s+targets\b", RegexOptions.IgnoreCase))
                if (!Continues.IsMatch(text[(m.Index + m.Length)..])) return true;

        var pattern = string.Join(@"\s+", d.Split(' ').Select(Word));
        foreach (Match m in Regex.Matches(text, @"\b" + pattern + @"(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            if (!Continues.IsMatch(text[(m.Index + m.Length)..])) return true;
        return false;
    }

    /// <summary>A word of the phrase as the card may print it: singular or
    /// plural ("target creature" for "two target creatures").</summary>
    private static string Word(string w)
    {
        var bare = w.TrimEnd(',');
        var stem = bare.Length > 3 && bare.EndsWith('s') && !bare.EndsWith("ss", StringComparison.Ordinal) ? bare[..^1] : bare;
        var plural = bare.Length > 2 && char.IsLetter(bare[^1]) ? "s?" : string.Empty;
        return Regex.Escape(stem) + plural + ",?";
    }
}
