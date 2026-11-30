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
        // "{X}, where X is ..." (Spell Rupture, Thassa's Rebuff) is an amount the
        // text defines, not an X the caster chooses: not this template.
        @"counter\s+target\s+(?<qualifier>(?:(?:artifact|creature|enchantment|instant|sorcery|planeswalker|battle)(?:,\s*or\s+|,\s*|\s+or\s+))+(?:artifact|creature|enchantment|instant|sorcery|planeswalker|battle)\s+|non(?:creature|artifact|enchantment|instant|sorcery|planeswalker|battle)\s+|creature\s+)?spell\s+unless\s+its\s+controller\s+pays\s+\{?(?<n>\d+|X\}?,\s*where\s+X\s+is\s+your\s+devotion\s+to\s+(?<dev>white|blue|black|red|green)|X(?!\}?,?\s*where\s+X\s+is))\}?",
        RegexOptions.IgnoreCase);

    // "... unless its controller pays {N}": the printed amount. The one reader
    // of it, shared by this template and every named counter-unless
    // definition (#3952), so no definition states its own amount.
    private static readonly Regex Amount = new(
        @"unless\s+its\s+controller\s+pays\s+\{?(?<n>\d+)\}?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The generic amount printed in "... unless its controller pays {N}" in
    /// <paramref name="text"/> (CR 118.12). Throws when the text states no
    /// such amount: a definition that asks a payment its text does not print
    /// is a defect, not a default.
    /// </summary>
    public static int PrintedAmount(string? text)
    {
        var m = Amount.Match(text ?? string.Empty);
        if (!m.Success)
            throw new InvalidOperationException($"the text states no \"unless its controller pays {{N}}\" amount: \"{text}\"");
        return int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// <see cref="PrintedAmount(string?)"/> read from <paramref name="cardName"/>'s
    /// printed text in the card data: for a definition built outside a cast
    /// (a unit test calling a factory's builder), so it asks the same amount
    /// as the one a real game builds from the text.
    /// </summary>
    public static int PrintedAmountOf(string cardName) =>
        PrintedAmount(PrintedCardText.Of(cardName));

    /// <summary>
    /// Every "... unless its controller pays {N}" amount in <paramref name="cardName"/>'s
    /// printed text, in printed order (Dazzling Denial: {2}, then {4} with a Bird).
    /// </summary>
    public static IReadOnlyList<int> PrintedAmountsOf(string cardName)
    {
        var text = PrintedCardText.Of(cardName);
        var all = Amount.Matches(text)
            .Select(m => int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        if (all.Count == 0) PrintedAmount(text); // throws with the text
        return all;
    }

    public int Priority => 100;
    public string Name => "CounterUnlessPay";
    public BotIntent Intent => BotIntent.Counter;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        // A spell whose text is more than this sentence (a rider: "plus {1}
        // for each Faerie", "if you control a Bird ... {4} instead", modes)
        // binds in part, asking the printed base amount, and is listed in
        // PartialTemplateBinds until its own definition reads the rider: it
        // stays castable until the owner decides otherwise (#3538). IsWhole
        // is the full-coverage reading: only a whole sentence counts as full.
        // Capture the cost payable and the (optional) "(non)creature" type
        // qualifier so the compiled row stays faithful to the oracle and
        // Rehydrate can dispatch to the right factory variant.
        var qualifier = m.Groups["qualifier"].Success
            ? m.Groups["qualifier"].Value.Trim().ToLowerInvariant()
            : string.Empty;
        var result = new Dictionary<string, string>
        {
            // {X} is the X the caster chooses (#4011); the pattern refuses
            // "{X}, where X is ..." (Spell Rupture).
            ["n"] = m.Groups["dev"].Success ? "devotion"
                : m.Groups["n"].Value.Equals("X", StringComparison.OrdinalIgnoreCase) ? "X"
                : PrintedAmount(m.Value).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["q"] = qualifier,
        };
        if (m.Groups["dev"].Success) result["dev"] = m.Groups["dev"].Value.ToLowerInvariant();
        foreach (var (key, value) in CounterSpellFactory.DestinationParams(oracleText)) result[key] = value;
        return result;
    }

    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

    // The sentence through its period: "pays {N}." or "pays {X}." with nothing
    // between, so "{X}, where X is ..." (an amount the text defines) is not it.
    private static readonly Regex WholeSentence = new(
        @"counter\s+target\s+(?:(?:(?:artifact|creature|enchantment|instant|sorcery|planeswalker|battle)(?:,\s*or\s+|,\s*|\s+or\s+))+(?:artifact|creature|enchantment|instant|sorcery|planeswalker|battle)\s+|non(?:creature|artifact|enchantment|instant|sorcery|planeswalker|battle)\s+|creature\s+)?spell\s+unless\s+its\s+controller\s+pays\s+\{?(?:\d+|X|X\}?,\s*where\s+X\s+is\s+your\s+devotion\s+to\s+(?:white|blue|black|red|green))\}?\s*\.",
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
        // CR 700.5 — "{X}, where X is your devotion to blue" (Thassa's Rebuff).
        if (@params.TryGetValue("dev", out var dev)
            && Enum.TryParse<Majik.Core.ValueObjects.ManaColor>(dev, ignoreCase: true, out var color))
            return CounterSpellFactory.CounterTargetSpellUnlessPayDevotion(
                ctx.Resolver, ctx.Stack, ctx.Caster, color, CounterSpellFactory.Destination(@params));
        // CR 107.3 — "unless its controller pays {X}" (Logic Knot, Spectral
        // Denial): the amount is the X the caster chose (#3961).
        if (@params.TryGetValue("n", out var raw) && raw.Equals("X", StringComparison.OrdinalIgnoreCase))
        {
            @params.TryGetValue("q", out var q);
            return CounterSpellFactory.CounterTargetSpellUnlessPayX(
                ctx.Resolver, ctx.Stack,
                string.Equals(q, "creature", StringComparison.OrdinalIgnoreCase),
                string.Equals(q, "noncreature", StringComparison.OrdinalIgnoreCase),
                CounterSpellFactory.Destination(@params),
                TypeList(q), NotType(q), q);
        }
        var n = int.TryParse(@params.TryGetValue("n", out var nv) ? nv : "0", out var parsed) ? parsed : 0;
        @params.TryGetValue("q", out var qualifier);
        var requireCreature = string.Equals(qualifier, "creature", StringComparison.OrdinalIgnoreCase);
        var requireNonCreature = string.Equals(qualifier, "noncreature", StringComparison.OrdinalIgnoreCase);
        return CounterSpellFactory.CounterTargetSpellUnlessPay(
            ctx.Resolver, ctx.Stack, n, requireCreature, requireNonCreature,
            CounterSpellFactory.Destination(@params), TypeList(qualifier), NotType(qualifier), qualifier);
    }

    /// <summary>CR 205.2a — the card types of a listed qualifier ("artifact or
    /// creature", "instant or sorcery"): the spell must have one of them.</summary>
    /// <summary>"nonartifact spell" (Revolutionary Rebuff): any spell but that
    /// type. "noncreature" keeps its own flag.</summary>
    private static Majik.Core.Cards.Types.CardType? NotType(string? qualifier) =>
        qualifier is { Length: > 3 } q && q.StartsWith("non", StringComparison.OrdinalIgnoreCase)
        && !q.Equals("noncreature", StringComparison.OrdinalIgnoreCase)
        && Enum.TryParse<Majik.Core.Cards.Types.CardType>(q[3..], ignoreCase: true, out var t) ? t : null;

    private static IReadOnlyList<Majik.Core.Cards.Types.CardType>? TypeList(string? qualifier) =>
        Majik.Core.Targeting.TargetCandidateService.SpellTypes((qualifier ?? string.Empty) + " spell");
}
