using System.Text.RegularExpressions;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Counter;

public sealed class CounterUnlessPayTemplate : ISpellTemplate
{
    // Optional "(non)creature" qualifier between "target" and "spell" — covers
    // Spell Pierce ("counter target noncreature spell unless ...") and the
    // hypothetical creature variant. Captured into the params dict so
    // Rehydrate can route to the right typed counter.
    private static readonly Regex Pattern = new(
        @"counter\s+target\s+(?<qualifier>noncreature\s+|creature\s+)?spell\s+unless\s+its\s+controller\s+pays\s+\{?(?<n>\d+)\}?",
        RegexOptions.IgnoreCase);

    public int Priority => 100;
    public string Name => "CounterUnlessPay";
    public BotIntent Intent => BotIntent.Counter;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        // A spell is bound fully or not at all (#3538, #3952): the sentence
        // must be the whole text, so a rider ("plus {1} for each Faerie",
        // "if you control a Bird ... {4} instead", modes) is never dropped.
        if (!IsWhole(oracleText)) return null;
        // Capture the cost payable and the (optional) "(non)creature" type
        // qualifier so the compiled row stays faithful to the oracle and
        // Rehydrate can dispatch to the right factory variant.
        var qualifier = m.Groups["qualifier"].Success
            ? m.Groups["qualifier"].Value.Trim().ToLowerInvariant()
            : string.Empty;
        var result = new Dictionary<string, string>
        {
            ["n"] = m.Groups["n"].Value,
            ["q"] = qualifier,
        };
        foreach (var (key, value) in CounterSpellFactory.DestinationParams(oracleText)) result[key] = value;
        return result;
    }

    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

    // The sentence through its period: "pays {N}." with nothing between.
    private static readonly Regex WholeSentence = new(
        @"counter\s+target\s+(?:noncreature\s+|creature\s+)?spell\s+unless\s+its\s+controller\s+pays\s+\{?\d+\}?\s*\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Text that may stand beside it: the exile destination this template
    // honours, and keyword lines that are the card's own (cycling, devoid, flash).
    private static readonly Regex Allowed = new(
        @"if\s+that\s+spell\s+is\s+countered\s+this\s+way,\s+exile\s+it\s+instead\s+of\s+putting\s+it\s+into\s+its\s+owner's\s+graveyard\.|^\s*(?:cycling\s+\{[^}]+\}|devoid|flash)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>Whether "counter target spell unless its controller pays {N}."
    /// is the whole of <paramref name="text"/> (reminder text, the exile
    /// destination and the card's keyword lines aside).</summary>
    public static bool IsWhole(string? text)
    {
        var t = Reminder.Replace(text ?? string.Empty, string.Empty);
        var m = WholeSentence.Match(t);
        if (!m.Success) return false;
        var rest = t[..m.Index] + t[(m.Index + m.Length)..];
        return Allowed.Replace(rest, string.Empty).Trim().Length == 0;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var n = int.TryParse(@params.TryGetValue("n", out var nv) ? nv : "0", out var parsed) ? parsed : 0;
        @params.TryGetValue("q", out var qualifier);
        var requireCreature = string.Equals(qualifier, "creature", StringComparison.OrdinalIgnoreCase);
        var requireNonCreature = string.Equals(qualifier, "noncreature", StringComparison.OrdinalIgnoreCase);
        return CounterSpellFactory.CounterTargetSpellUnlessPay(
            ctx.Resolver, ctx.Stack, n, requireCreature, requireNonCreature,
            CounterSpellFactory.Destination(@params));
    }
}
