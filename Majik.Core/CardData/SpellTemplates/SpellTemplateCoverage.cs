using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #3538 — which part of a spell's text a template's match accounts for.
/// A template's pattern is usually unanchored, so it can match one phrase of
/// a longer text and silently drop the rest (Lightning Helix bound as "deals
/// 3 damage to any target" with no life gain). The span a template uses is
/// found without reading its pattern: words are trimmed from each end of the
/// text for as long as the template still matches with the same parameters.
/// What is left outside that span is text the template ignores.
/// </summary>
public static class SpellTemplateCoverage
{
    /// <summary>A parameter a composing template sets to the parts it binds
    /// with text left over (a clause whose template drops part of it).</summary>
    public const string UnaccountedKey = "__unaccounted";

    /// <summary>The default <see cref="ISpellTemplate.ImpliedText"/>: none.</summary>
    public static readonly IReadOnlyList<Regex> NoImpliedText = Array.Empty<Regex>();

    /// <summary>Implied-text patterns, case-insensitive.</summary>
    public static IReadOnlyList<Regex> Implied(params string[] patterns) =>
        patterns.Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.Compiled)).ToArray();

    private static readonly ConcurrentDictionary<(ISpellTemplate, string), string> Cache = new();

    /// <summary>A keyword line the cast path binds by itself (an alternative
    /// or additional cost, a cast permission, or a cast trigger), not by the
    /// resolution template: "Kicker {4}", "Flashback {2}{R}", "Spectacle {R}".
    /// Only the keyword and its cost; a rider such as "if this spell was
    /// kicked" is resolution text and must be accounted for.</summary>
    private static readonly Regex KeywordLine = new(
        @"(?<![\w-])(?:Kicker|Multikicker|Flashback|Spectacle|Buyback|Overload|Madness|Retrace|Jump-start|Escape|Cycling|[A-Z][a-z]*cycling|Devoid|Improvise|Dredge|Rebound|Storm|Cascade|Entwine|Replicate|Foretell|Surge|Evoke|Convoke|Delve|Split second|Harmonize|Mayhem|Plot|Disturb)(?![\w-])(?:\s+\d+\b(?=\s*(?:\(|$|[A-Z])))?(?:\s*(?:—\s*)?(?:\{[^}]+\})+(?:,\s*[^.]*?)?)?",
        RegexOptions.Compiled);

    /// <summary>
    /// CR 601.2f — "As an additional cost to cast this spell, …". The text
    /// normalizer strips this sentence before templates see the text, so a
    /// template matching the rest would bind the spell with the cost unpaid
    /// (Village Rites resolved without its sacrifice). A template accounts for
    /// it only by declaring it in <see cref="ISpellTemplate.ImpliedText"/>,
    /// matched against the raw text.
    /// </summary>
    private static readonly Regex AdditionalCostSentence = new(
        @"as\s+an\s+additional\s+cost\s+to\s+cast\s+this\s+spell,\s+[^.]+\.",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>What <paramref name="template"/> leaves unaccounted for in
    /// the whole card: its text, and an additional-cost sentence it does not
    /// pay. "" when it accounts for everything.</summary>
    public static string Unaccounted(ISpellTemplate template, SpellBindContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var rest = template is ModalChooseOneTemplate modal ? modal.Unaccounted(ctx) : Unaccounted(template, ctx.Text);
        var cost = AdditionalCostSentence.Match(ctx.RawText);
        // #4014 — a modelled cost is charged with the definition
        // (PrintedAdditionalCost.Attach), so its sentence is accounted for.
        if (cost.Success && !template.ImpliedText.Any(r => r.IsMatch(cost.Value))
            && !PrintedAdditionalCost.IsModelled(ctx.RawText))
            rest = rest.Length == 0 ? cost.Value : cost.Value + " … " + rest;
        return rest;
    }

    /// <summary>True when <paramref name="template"/>'s match accounts for
    /// all of <paramref name="text"/>.</summary>
    public static bool AccountsForAll(ISpellTemplate template, string text) =>
        Unaccounted(template, text).Length == 0;

    private static readonly Regex NotMeaningful = new(@"[\s~.,;:""'—-]+", RegexOptions.Compiled);

    /// <summary>The words of <paramref name="text"/> outside the span
    /// <paramref name="template"/> uses, or "" when it accounts for all of it
    /// (or does not match at all).</summary>
    public static string Unaccounted(ISpellTemplate template, string text)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(text);
        return Cache.GetOrAdd((template, text), static k => Compute(k.Item1, k.Item2, knownDropsAccounted: true));
    }

    /// <summary><see cref="Unaccounted(ISpellTemplate, string)"/> without the
    /// <see cref="KnownDroppedRuns"/> exemption: what the template really
    /// leaves out. The guard test reads it to keep that list shrink-only.</summary>
    internal static string UnaccountedWithKnownDrops(ISpellTemplate template, string text) =>
        Compute(template, text, knownDropsAccounted: false);

    private static string Compute(ISpellTemplate template, string text, bool knownDropsAccounted)
    {
        var full = SpellTemplateBindHelper.CachedTryExtractParams(template, text);
        if (full is null) return "";
        var words = WordSpan.Matches(text).Select(m => (m.Index, m.Length, m.Value)).ToArray();
        var n = words.Length;
        // The words [from, to) without the run [skipFrom, skipTo).
        string Join(int from, int to, int skipFrom = -1, int skipTo = -1) =>
            string.Join(' ', Enumerable.Range(from, to - from).Where(i => i < skipFrom || i >= skipTo).Select(i => words[i].Value));
        bool Keeps(string candidate)
        {
            IReadOnlyDictionary<string, string>? p;
            try { p = template.TryExtractParams(candidate); }
            catch (Exception) { return false; }
            return p is not null && p.Count == full.Count
                && p.All(kv => full.TryGetValue(kv.Key, out var v) && v == kv.Value);
        }

        // The span the match needs: trim words from each end while the
        // template still matches with the same parameters.
        int lo = 0, hi = n;
        while (hi - lo > 1 && Keeps(Join(lo, hi - 1))) hi--;
        while (hi - lo > 1 && Keeps(Join(lo + 1, hi))) lo++;

        var accounted = new bool[n];
        for (var i = lo; i < hi; i++) accounted[i] = true;
        // Inside the span, words the template matches without using (an
        // optional group it does not read) are dropped text too: a run of
        // words whose removal leaves the parameters unchanged is not accounted
        // for. Runs, longest first, and not single words only: an optional
        // group of several words ("and gains hexproof", "you control",
        // "up to two") cannot be found one word at a time, because the
        // pattern needs all of its words or none (#4730: Blossoming Defense
        // bound as a +2/+2 pump with no hexproof and no "you control").
        for (var i = lo + 1; i < hi - 1; i++)
            for (var j = hi - 1; j > i; j--)
            {
                if (Enumerable.Range(i, j - i).All(k => Filler.IsMatch(words[k].Value))) continue;
                if (!Keeps(Join(lo, hi, i, j))) continue;
                for (var k = i; k < j; k++) accounted[k] = false;
                i = j - 1;
                break;
            }

        // Text the cast path binds by itself, labels, and text the template
        // implements without matching it.
        foreach (var re in knownDropsAccounted ? Exempt(template).Concat(KnownDropped(template)) : Exempt(template))
            foreach (Match m in re.Matches(text))
                for (var i = 0; i < n; i++)
                    if (words[i].Index >= m.Index && words[i].Index + words[i].Length <= m.Index + m.Length) accounted[i] = true;

        var rest = new List<string>();
        if (full.TryGetValue(UnaccountedKey, out var inner) && inner.Length > 0) rest.Add(inner);
        var run = new List<string>();
        for (var i = 0; i <= n; i++)
        {
            if (i < n && !accounted[i]) { run.Add(words[i].Value); continue; }
            if (run.Count > 0 && NotMeaningful.Replace(string.Join("", run), "").Length > 0
                && !run.All(w => Filler.IsMatch(w))) rest.Add(string.Join(' ', run));
            run.Clear();
        }
        return string.Join(" … ", rest);
    }

    private static readonly Regex WordSpan = new(@"\S+", RegexOptions.Compiled);

    /// <summary>Words a pattern may make optional without changing meaning:
    /// articles, punctuation, and the connectives "and" and "then" (CR 608.2c:
    /// a sequence is followed in order either way).</summary>
    private static readonly Regex Filler = new(
        @"^(?:a|an|the|and|then|~|—|-|•|,|\.|;|:|""|')[,.]?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// CR 207.2c — an ability word ("Converge —", "Revolt —") is a label with
    /// no rules meaning; only the label is exempt, the text after it is not.
    /// </summary>
    private static readonly Regex AbilityWordLabel = new(
        @"(?:^|(?<=[.)]\s))[A-Z][a-z]+(?:\s[a-z]+)?\s—", RegexOptions.Compiled);

    /// <summary>
    /// Debt, shrink-only (#4730): runs of words that a template matches and
    /// drops, found when the run check was added, in families other than the
    /// keyword grants that change fixed. They stay exempt so that no spell
    /// castable before becomes uncastable by that change; each row goes when
    /// its template reads the words or stops matching them. Keyed by
    /// <see cref="ISpellTemplate.Name"/>. The guard test fails on a row no
    /// card needs any more, and nothing may be added.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlyList<Regex>> KnownDroppedRuns =
        new Dictionary<string, IReadOnlyList<Regex>>(StringComparer.Ordinal)
        {
            // CR 115.1 / 601.2c — "up to N target …": one target is asked for.
            ["ReanimateFromGraveyard"] = Implied(@"up\s+to\s+(?:one|two|three|four|five|six)(?=\s+target\b)"),
            ["ReanimateToBattlefield"] = Implied(@"up\s+to\s+(?:one|two|three|four|five|six)(?=\s+target\b)"),
            ["TapTarget"] = Implied(@"(?:up\s+to\s+(?:one|two|three)|one\s+or\s+two)(?=\s+target\b)"),
            ["ShuffleGraveyardIntoLibrary"] = Implied(@"up\s+to\s+(?:three|four)\s+target\s+cards\s+from"),
            // "up to two basic land cards": the count is not read.
            ["SearchLandToBattlefieldTapped"] = Implied(@"up\s+to(?=\s+(?:two|three)\s+basic\b)"),
            // "counter target creature or Aura spell": any spell can be targeted.
            ["CounterTargetSpell"] = Implied(@"(?<=counter\s+target\s+)[\w-]+\s+or\s+[\w-]+(?=\s+spell\b)"),
            // "Two target creatures each get +2/+0 and gain trample": this
            // template binds no effect at all.
            ["MultiTargetCreaturesEachGetPump"] = Implied(@"and\s+gains?\s+[\w\s,]+?(?=\s+until\s+end\s+of\s+turn)"),
            // "… under its owner's control".
            ["PumpThenReturn"] = Implied(@"under\s+its\s+owner's\s+control"),
            // "up to N" in a clause whose own template is listed above, and
            // sentences and riders between the clauses the composer binds.
            ["ClauseComposition"] = Implied(
                @"up\s+to(?:\s+(?:one|two|three))?(?=\s+(?:target|(?:two|three)\s+basic)\b)",
                @"it\s+can't\s+be\s+regenerated\.",
                @"untap\s+(?:it|that\s+creature)\.",
                @"reveal\s+it,\s+put\s+it\s+into\s+your\s+hand,\s+then",
                @"until\s+end\s+of\s+turn\.\s+untap\s+that\s+creature\.\s+it\s+gains\s+haste"),
        };

    private static IEnumerable<Regex> KnownDropped(ISpellTemplate template) =>
        KnownDroppedRuns.TryGetValue(template.Name, out var runs) ? runs : Array.Empty<Regex>();

    /// <summary>
    /// "sacrifices a creature of their choice": wording with no rules meaning
    /// of its own. The player who sacrifices is the one who chooses what
    /// (CR 701.21a: a player sacrifices a permanent they control), with or
    /// without these words.
    /// </summary>
    private static readonly Regex OfTheirChoice = new(
        @"(?<=\bsacrifices?\s+(?:a|an|\w+)\s+[\w\s-]+?)\bof\s+their\s+choice\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static IEnumerable<Regex> Exempt(ISpellTemplate template)
    {
        yield return KeywordLine;
        yield return AbilityWordLabel;
        yield return OfTheirChoice;
        foreach (var r in template.ImpliedText) yield return r;
    }
}
