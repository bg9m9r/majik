using System.Text.RegularExpressions;
using Majik.Core.Definitions;
using Majik.Core.Layers;

namespace Majik.Core.CardText.Families;

/// <summary>The pieces the power-and-toughness and keyword effects share: a subject, a verb that agrees with it, a signed
/// pair, a keyword list and a duration. Each piece is read through the grammar, never by this class.</summary>
internal static class EffectPhrases
{
    public const string DurationWords = @"(?:until end of turn|for as long as [^.]+)";

    public const string Pt = @"[+-](?:\d+|X)";

    public static Regex Compile(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The subject, read by whichever filter family takes it; null when none does.</summary>
    public static Affected? Subject(IGrammar grammar, Phrase phrase, string subject) =>
        grammar.Read<Affected>(NodeKind.Filter, phrase with { Text = subject });

    /// <summary>A plural subject ("creatures you control") agrees with "get" and "gain"; every other, "each creature you
    /// control" among them, with "gets" and "gains".</summary>
    public static bool Agrees(Affected who, string verb, string stem) => verb == Verb(who, stem);

    public static string Verb(Affected who, string stem) =>
        who is Affected.Each { Distributive: false } or Affected.Target { Distributive: true } ? stem : stem + "s";

    public static DurationDef? Duration(IGrammar grammar, Phrase phrase, string words) =>
        grammar.Read<DurationDef>(NodeKind.Duration, phrase with { Text = words });

    public static EffectDef.ModifyPt? Pump(IGrammar grammar, Phrase phrase, Affected who, string power, string toughness, DurationDef duration) =>
        grammar.Read<QuantityDef>(NodeKind.Quantity, phrase with { Text = power }) is { } p
        && grammar.Read<QuantityDef>(NodeKind.Quantity, phrase with { Text = toughness }) is { } t
            ? new EffectDef.ModifyPt(who, p, t, duration)
            : null;

    private static readonly Regex ProtectionGroup = Compile(@"protection from [a-z]+(?: and from [a-z]+)+");

    /// <summary>"a", "a and b", "a, b, and c"; a protection from several qualities is one item of the list ("flying and protection
    /// from green and from white"). A list that is not written the way <see cref="KeywordList"/> writes it is not read, so a node
    /// renders back to the words it was read from.</summary>
    public static Seq<AbilityDef.Keyword>? Keywords(IGrammar grammar, Phrase phrase, string list)
    {
        var groups = new List<string>();
        var plain = ProtectionGroup.Replace(list, m => { groups.Add(m.Value); return $"\u0001{groups.Count - 1}\u0001"; });
        // "a", "a and b", "a, b, and c": a pair takes "and" alone, three or more take commas and "and" before the last.
        string[] words;
        if (plain.Contains(", and ", StringComparison.Ordinal))
        {
            words = plain.Replace(", and ", ", ", StringComparison.Ordinal).Split(", ");
            if (words.Length < 3) return null;
        }
        else if (plain.Contains(" and ", StringComparison.Ordinal))
        {
            words = plain.Split(" and ");
            if (words.Length != 2 || words.Any(w => w.Contains(',', StringComparison.Ordinal))) return null;
        }
        else
        {
            if (plain.Contains(',', StringComparison.Ordinal)) return null;
            words = [plain];
        }

        var found = new List<AbilityDef.Keyword>();
        foreach (var word in words)
        {
            var spoken = word.StartsWith('\u0001') ? groups[int.Parse(word.Trim('\u0001'), System.Globalization.CultureInfo.InvariantCulture)] : word;
            foreach (var one in spoken.Split(" and from "))
            {
                var alone = one.StartsWith("protection from ", StringComparison.Ordinal) ? one : $"protection from {one}";
                if (grammar.Read<AbilityDef.Keyword>(NodeKind.Keyword, phrase with { Text = spoken == word ? word : alone }) is not { } keyword) return null;
                found.Add(keyword);
            }
        }

        var read = new Seq<AbilityDef.Keyword>(found);
        return Items(read.Select(k => SliceInfo.Lower(k.Name)).ToList()) .SequenceEqual(Items(words.Select(w => w.StartsWith('\u0001') ? groups[int.Parse(w.Trim('\u0001'), System.Globalization.CultureInfo.InvariantCulture)] : w).ToList(), alreadyGrouped: true)) ? read : null;
    }

    /// <summary>The items of a list: each keyword, and the qualities of a protection written as one ("protection from red and from blue").</summary>
    private static List<string> Items(List<string> names, bool alreadyGrouped = false)
    {
        if (alreadyGrouped) return names;
        var items = new List<string>();
        foreach (var name in names)
        {
            if (name.StartsWith("protection from ", StringComparison.Ordinal) && items.Count > 0 && items[^1].StartsWith("protection from ", StringComparison.Ordinal))
                items[^1] += $" and from {name["protection from ".Length..]}";
            else items.Add(name);
        }

        return items;
    }

    public static string KeywordList(IRenderer renderer, Seq<AbilityDef.Keyword> keywords)
    {
        var words = Items(keywords.Select(k => renderer.Render(NodeKind.Keyword, k)).ToList());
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
