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
    private static readonly ConcurrentDictionary<(ISpellTemplate, string), string> Cache = new();

    /// <summary>A keyword line the cast path binds by itself (an alternative
    /// or additional cost, a cast permission, or a cast trigger), not by the
    /// resolution template: "Kicker {4}", "Flashback {2}{R}", "Spectacle {R}".
    /// Only the keyword and its cost; a rider such as "if this spell was
    /// kicked" is resolution text and must be accounted for.</summary>
    private static readonly Regex KeywordLine = new(
        @"(?<![\w-])(?:Kicker|Multikicker|Flashback|Spectacle|Buyback|Overload|Madness|Retrace|Jump-start|Escape|Cycling|Rebound|Storm|Cascade|Entwine|Replicate|Foretell|Surge|Evoke|Convoke|Delve|Split second|Harmonize|Mayhem|Plot|Disturb)(?![\w-])(?:\s*(?:—\s*)?(?:\{[^}]+\})+(?:,\s*[^.]*?)?)?",
        RegexOptions.Compiled);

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
        return Cache.GetOrAdd((template, text), static k => Compute(k.Item1, k.Item2));
    }

    private static string Compute(ISpellTemplate template, string text)
    {
        var full = SpellTemplateBindHelper.CachedTryExtractParams(template, text);
        if (full is null) return "";
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int lo = 0, hi = words.Length;
        while (hi - lo > 1 && Same(template, words, lo, hi - 1, full)) hi--;
        while (hi - lo > 1 && Same(template, words, lo + 1, hi, full)) lo++;
        var left = string.Join(' ', words[..lo]);
        var right = string.Join(' ', words[hi..]);
        var rest = KeywordLine.Replace((left + " " + right), " ").Trim();
        return NotMeaningful.Replace(rest, "").Length == 0 ? "" : rest;
    }

    private static bool Same(ISpellTemplate template, string[] words, int lo, int hi,
        IReadOnlyDictionary<string, string> full)
    {
        IReadOnlyDictionary<string, string>? p;
        try { p = template.TryExtractParams(string.Join(' ', words[lo..hi])); }
        catch (Exception) { return false; }
        return p is not null && p.Count == full.Count
            && p.All(kv => full.TryGetValue(kv.Key, out var v) && v == kv.Value);
    }
}
