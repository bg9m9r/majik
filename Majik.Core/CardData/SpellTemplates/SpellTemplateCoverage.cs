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
        var rest = template is IBindsThroughOtherTemplates through ? through.Unaccounted(ctx) : Unaccounted(template, ctx.Text);
        var cost = AdditionalCostSentence.Match(ctx.RawText);
        // #4014 — a modelled cost is charged with the definition
        // (PrintedAdditionalCost.Attach), so its sentence is accounted for.
        if (cost.Success && !template.ImpliedText.Any(r => r.IsMatch(cost.Value))
            && !PrintedAdditionalCost.IsModelled(ctx.RawText))
            rest = rest.Length == 0 ? cost.Value : cost.Value + " … " + rest;
        return rest;
    }

    /// <summary>
    /// #4887 — a template that binds a spell's text through other templates
    /// (the modal composer's modes; the convoke and strive wrappers, whose
    /// keyword line the cast path reads and whose effect another template
    /// binds). Its own pattern says nothing about the words of that text, so
    /// it accounts for what the templates it binds through account for, and
    /// says so here. Without this a wrapper bound a spell "in full" whatever
    /// its inner template dropped (Nissa's Expedition's "up to two", #4839),
    /// or with no effect at all. Every template holding the registry
    /// implements it, or reports through <see cref="UnaccountedKey"/> as the
    /// clause composer does (guard: DroppedRunCoverageTests).
    /// </summary>
    public interface IBindsThroughOtherTemplates
    {
        /// <summary>What the templates this one binds <paramref name="ctx"/>
        /// through leave unaccounted for; "" when nothing.</summary>
        string Unaccounted(SpellBindContext ctx);
    }

    /// <summary>
    /// The binding a wrapper template takes for the text under its keyword
    /// line: the first template that accounts for all of it, else the first
    /// that binds at all (bound only for a spell listed as a partial bind).
    /// The wrappers are skipped: one does not bind through another.
    /// </summary>
    internal static (ISpellTemplate Template, Majik.Core.Game.SpellDefinition Definition)? InnerBinding(
        SpellTemplateRegistry registry, SpellBindContext ctx) =>
        registry.FirstBinding(ctx,
            skip: static t => t is Templates.Bespoke.ConvokeTemplate or Templates.Bespoke.StriveTemplate,
            accept: t => Unaccounted(t, ctx).Length == 0, partialFallback: true);

    /// <summary>What a wrapper template leaves unaccounted for: what its
    /// <see cref="InnerBinding"/> leaves, or the whole text when no template
    /// binds it.</summary>
    internal static string UnaccountedThrough(SpellTemplateRegistry registry, SpellBindContext ctx) =>
        InnerBinding(registry, ctx) is { } inner ? Unaccounted(inner.Template, ctx) : ctx.Text;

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
        if (Cache.TryGetValue((template, text), out var known)) return known;
        // #4857 — a text tried as a removal candidate is not a card's or a
        // clause's text: its result lives for the check that tried it only.
        if (_probe is { } probe)
        {
            if (!probe.Coverage.TryGetValue((template, text), out var tried))
                probe.Coverage[(template, text)] = tried = Compute(template, text);
            return tried;
        }
        return Cache.GetOrAdd((template, text), static k => Compute(k.Item1, k.Item2));
    }

    /// <summary>
    /// #4857 — what a check holds while it tries removal candidates: the
    /// results for texts that are no card's and no clause's. The check of one
    /// text tries up to n² shortened copies of it, and a composing template
    /// binds the clauses of each; none of that is kept past the check, so the
    /// process-wide caches hold real texts only.
    /// </summary>
    internal sealed class Probe
    {
        public readonly Dictionary<(ISpellTemplate, string), string> Coverage = new();
        public readonly Dictionary<(ISpellTemplate, string), IReadOnlyDictionary<string, string>?> Extracted = new();
    }

    [ThreadStatic] private static Probe? _probe;

    /// <summary>The check trying removal candidates on this thread, if any:
    /// <see cref="SpellTemplateBindHelper.CachedTryExtractParams"/> keeps what
    /// it reads for a candidate here.</summary>
    internal static Probe? Probing => _probe;

    /// <summary>
    /// #4857 — a template that binds other templates' text (the clause
    /// composer) and can tell, without binding a candidate, that it cannot
    /// give the parameters it gave for the whole text. The check asks it
    /// before each removal it tries; a "no" must be certain, and anything else
    /// is settled by <see cref="ISpellTemplate.TryExtractParams(string)"/> as
    /// for every other template, so what the check finds is unchanged.
    /// </summary>
    internal interface IRulesOutCandidates
    {
        /// <summary>True only when <see cref="ISpellTemplate.TryExtractParams(string)"/>
        /// of <paramref name="candidate"/> certainly differs from <paramref name="full"/>.</summary>
        bool CannotGive(string candidate, IReadOnlyDictionary<string, string> full);
    }

    /// <summary>Runs <paramref name="read"/> as the check runs a removal
    /// candidate: nothing it reads is kept. For the tests that bind
    /// candidates themselves.</summary>
    internal static T AsCandidate<T>(Func<T> read)
    {
        var outer = _probe;
        _probe ??= new Probe();
        try { return read(); }
        finally { _probe = outer; }
    }

    /// <summary>The texts with a kept result here or in the extract cache,
    /// for the guard that removal candidates are not kept (#4857).</summary>
    internal static IReadOnlySet<string> KeptTexts =>
        Cache.Keys.Select(k => k.Item2).Concat(SpellTemplateBindHelper.KeptTexts).ToHashSet(StringComparer.Ordinal);

    /// <summary>Forgets every kept result: a test's cold start.</summary>
    internal static void ForgetForTests()
    {
        Cache.Clear();
        SpellTemplateBindHelper.ForgetForTests();
        OracleSpellBinder.ForgetBoundClausesForTests();
    }

    private static string Compute(ISpellTemplate template, string text)
    {
        var full = SpellTemplateBindHelper.CachedTryExtractParams(template, text);
        if (full is null) return "";
        var words = WordSpan.Matches(text).Select(m => (m.Index, m.Length, m.Value)).ToArray();
        var n = words.Length;
        // The words [from, to) without the run [skipFrom, skipTo).
        string Join(int from, int to, int skipFrom = -1, int skipTo = -1) =>
            string.Join(' ', Enumerable.Range(from, to - from).Where(i => i < skipFrom || i >= skipTo).Select(i => words[i].Value));
        var rulesOut = template as IRulesOutCandidates;
        // What is read for this text's candidates, dropped with the check.
        Probe? tried = null;
        bool Keeps(string candidate)
        {
            IReadOnlyDictionary<string, string>? p;
            var outer = _probe;
            _probe ??= tried ??= new Probe();
            try
            {
                if (rulesOut?.CannotGive(candidate, full) == true) return false;
                p = SpellTemplateBindHelper.CountedRead(template, candidate);
            }
            catch (Exception) { return false; }
            finally { _probe = outer; }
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
        foreach (var re in Exempt(template))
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
    /// "sacrifices a creature of their choice": wording with no rules meaning
    /// of its own. The player who sacrifices is the one who chooses what
    /// (CR 701.21a: a player sacrifices a permanent they control), with or
    /// without these words.
    /// </summary>
    private static readonly Regex OfTheirChoice = new(
        @"(?<=\bsacrifices?\s+(?:a|an|\w+)\s+[\w\s-]+?)\bof\s+their\s+choice\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>#4863 — a keyword ability of the card in its owner's hand,
    /// bound from the keyword line for every card (<c>ZoneKeywords</c>), not
    /// by the resolution template: "Transmute {1}{U}{U}" (CR 702.53a),
    /// "Reinforce 1—{1}{W}" (CR 702.77a). Cycling is in
    /// <see cref="KeywordLine"/>.</summary>
    private static readonly Regex HandAbilityKeywordLine = new(
        @"(?<![\w-])(?:Transmute\s+(?:\{[^}]+\})+|Reinforce\s+(?:\d+|X)\s?—\s?(?:\{[^}]+\})+)",
        RegexOptions.Compiled);

    private static IEnumerable<Regex> Exempt(ISpellTemplate template)
    {
        yield return KeywordLine;
        yield return HandAbilityKeywordLine;
        yield return AbilityWordLabel;
        yield return OfTheirChoice;
        foreach (var r in template.ImpliedText) yield return r;
    }
}
