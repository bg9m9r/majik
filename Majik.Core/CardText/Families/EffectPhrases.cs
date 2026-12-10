using System.Text.RegularExpressions;
using Majik.Core.Definitions;
using Majik.Core.Layers;

namespace Majik.Core.CardText.Families;

/// <summary>The pieces the power-and-toughness and keyword effects share: a subject, a verb that agrees with it, a signed
/// pair, a keyword list and a duration. Each piece is read through the grammar, never by this class.</summary>
internal static class EffectPhrases
{
    public const string Pt = @"[+-](?:\d+|X)";

    public static Regex Compile(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The subject, read by whichever filter family takes it; null when none does.</summary>
    public static Affected? Subject(IGrammar grammar, Phrase phrase, string subject) =>
        grammar.Read<Affected>(NodeKind.Filter, phrase with { Text = subject });

    /// <summary>A plural subject ("creatures you control") agrees with "get" and "gain"; every other with "gets" and "gains".</summary>
    public static bool Agrees(Affected who, string verb, string stem) =>
        verb == (who is Affected.Each ? stem : stem + "s");

    public static string Verb(Affected who, string stem) => who is Affected.Each ? stem : stem + "s";

    public static DurationDef? Duration(IGrammar grammar, Phrase phrase, string words) =>
        grammar.Read<DurationDef>(NodeKind.Duration, phrase with { Text = words });

    public static EffectDef.ModifyPt? Pump(IGrammar grammar, Phrase phrase, Affected who, string power, string toughness, DurationDef duration) =>
        grammar.Read<QuantityDef>(NodeKind.Quantity, phrase with { Text = power }) is { } p
        && grammar.Read<QuantityDef>(NodeKind.Quantity, phrase with { Text = toughness }) is { } t
            ? new EffectDef.ModifyPt(who, p, t, duration)
            : null;

    /// <summary>"a", "a and b", "a, b, and c".</summary>
    public static Seq<AbilityDef.Keyword>? Keywords(IGrammar grammar, Phrase phrase, string list)
    {
        // "a", "a and b", "a, b, and c": a pair takes "and" alone, three or more take commas and "and" before the last.
        string[] words;
        if (list.Contains(", and ", StringComparison.Ordinal))
        {
            words = list.Replace(", and ", ", ", StringComparison.Ordinal).Split(", ");
            if (words.Length < 3) return null;
        }
        else if (list.Contains(" and ", StringComparison.Ordinal))
        {
            words = list.Split(" and ");
            if (words.Length != 2 || words.Any(w => w.Contains(',', StringComparison.Ordinal))) return null;
        }
        else
        {
            if (list.Contains(',', StringComparison.Ordinal)) return null;
            words = [list];
        }

        var found = new List<AbilityDef.Keyword>();
        foreach (var word in words)
        {
            if (grammar.Read<AbilityDef.Keyword>(NodeKind.Keyword, phrase with { Text = word }) is not { } keyword) return null;
            found.Add(keyword);
        }

        return new Seq<AbilityDef.Keyword>(found);
    }

    public static string KeywordList(IRenderer renderer, Seq<AbilityDef.Keyword> keywords)
    {
        var words = keywords.Select(k => renderer.Render(NodeKind.Keyword, k)).ToList();
        return words.Count switch
        {
            1 => words[0],
            2 => $"{words[0]} and {words[1]}",
            _ => $"{string.Join(", ", words[..^1])}, and {words[^1]}",
        };
    }

    public static string Pair(IRenderer renderer, QuantityDef power, QuantityDef toughness) =>
        $"{renderer.Render(NodeKind.Quantity, power)}/{renderer.Render(NodeKind.Quantity, toughness)}";
}
