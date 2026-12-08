using System.Text.RegularExpressions;

namespace Majik.Core.CardData.SpellTemplates.Templates.Counters;

/// <summary>
/// #4730 — the two riders of a "target creature gets / gains … until end of
/// turn" spell that the pump and keyword templates used to match and drop:
/// whose creature it may target ("you control", CR 115.1) and the keywords it
/// gains (CR 611.2a, applied in layer 6, CR 613.1f). A template captures both
/// with <see cref="Who"/> and <see cref="Gains"/> and puts what
/// <see cref="Keywords"/> can read in its parameters; a phrase it cannot read
/// stays out of them, so the coverage check sees it as dropped text.
/// </summary>
internal static class CreatureGrantPhrase
{
    /// <summary>The parameter holding the target phrase, present only when the
    /// text restricts the target's controller.</summary>
    internal const string TargetParam = "target";

    /// <summary>The parameter holding the gained keywords, comma-separated in
    /// the engine's spelling; absent when the text grants none.</summary>
    internal const string KeywordsParam = "kw";

    /// <summary>Pattern fragment after "target creature": the controller restriction.</summary>
    internal const string Who =
        @"(?:\s+(?<who>you\s+control|an\s+opponent\s+controls|you\s+don'?t\s+control))?";

    /// <summary>Pattern fragment: "and gains flying", "and gains first strike
    /// and trample", "and gains flying, vigilance, and haste".</summary>
    internal const string Gains = @"(?:\s+and\s+gains?\s+(?<kw>[\w\s,'-]+?))?";

    /// <summary>
    /// The keyword abilities these templates grant: those the engine enforces
    /// by reading the permanent's computed keywords (combat, and hexproof and
    /// shroud in target legality). Protection (CR 702.16) and ward (CR 702.21)
    /// are not here: the engine enforces them from an ability object, not from
    /// a keyword in the computed set, so a spell granting one is not bound by
    /// these templates.
    /// </summary>
    internal const string KeywordAlt =
        @"flying|trample|first\s+strike|double\s+strike|deathtouch|lifelink|vigilance|haste|reach|menace|indestructible|hexproof|shroud|shadow|fear|intimidate|wither|infect";

    private static readonly Regex OneKeyword = new(
        @"^(?:" + KeywordAlt + @")$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Separator = new(
        @"\s*,\s*and\s+|\s*,\s*|\s+and\s+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The keywords of <paramref name="phrase"/> ("first strike and
    /// trample") in the engine's spelling, or null when any part of it is not
    /// one of <see cref="KeywordAlt"/>.</summary>
    internal static IReadOnlyList<string>? Keywords(string phrase)
    {
        var parts = Separator.Split(phrase.Trim());
        var keywords = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            var word = Regex.Replace(part.Trim(), @"\s+", " ");
            if (!OneKeyword.IsMatch(word)) return null;
            keywords.Add(CountersSpellFactory.NormaliseKeyword(word));
        }
        return keywords.Count == 0 ? null : keywords;
    }

    /// <summary>
    /// Adds the riders <paramref name="m"/> captured to <paramref name="params"/>.
    /// A gained phrase <see cref="Keywords"/> cannot read ("your choice of
    /// deathtouch or lifelink", "protection from red") adds nothing: the
    /// words are then text the template matched and did not use, which
    /// <see cref="SpellTemplateCoverage"/> reports, so the spell is not bound
    /// as if the template had read them.
    /// </summary>
    internal static void Add(Match m, Dictionary<string, string> @params)
    {
        AddTarget(m, @params);
        if (m.Groups["kw"].Success && Keywords(m.Groups["kw"].Value) is { } keywords)
            @params[KeywordsParam] = string.Join(",", keywords);
    }

    /// <summary>Adds the controller restriction <paramref name="m"/> captured
    /// (<see cref="Who"/>), if any, to <paramref name="params"/>.</summary>
    internal static void AddTarget(Match m, Dictionary<string, string> @params)
    {
        var attacking = m.Groups["attacking"].Success ? "attacking " : "";
        if (m.Groups["who"].Success)
            @params[TargetParam] = $"target {attacking}creature {NormaliseWho(m.Groups["who"].Value)}";
        else if (attacking.Length > 0)
            @params[TargetParam] = "target attacking creature";
    }

    /// <summary>The target phrase the parameters carry ("target creature" when none).</summary>
    internal static string TargetPhrase(IReadOnlyDictionary<string, string> @params) =>
        @params.TryGetValue(TargetParam, out var target) ? target : "target creature";

    /// <summary>The keywords the parameters carry (none when absent).</summary>
    internal static IReadOnlyList<string> GrantedKeywords(IReadOnlyDictionary<string, string> @params) =>
        @params.TryGetValue(KeywordsParam, out var kw) && kw.Length > 0 ? kw.Split(',') : Array.Empty<string>();

    private static string NormaliseWho(string who)
    {
        var w = Regex.Replace(who.Trim().ToLowerInvariant(), @"\s+", " ");
        return w == "you dont control" ? "you don't control" : w;
    }
}
