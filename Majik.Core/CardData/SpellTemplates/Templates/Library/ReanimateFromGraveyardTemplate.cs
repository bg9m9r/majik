using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Library;

public sealed class ReanimateFromGraveyardTemplate : ISpellTemplate
{
    // Captures "Return [up to N|X|two|three|...]? target [kind chain]? card[s]
    // [extra filters]? from your graveyard to your hand". Catches both
    // single-target (Raise Dead, Call to Mind) and multi-target / variable-N
    // (Soul Salvage, Death Denied, Macabre Waltz, Aphetto Dredging) variants.
    //
    // The runtime stub returns ONE chosen target card to its owner's hand — a
    // v1 simplification for multi-target wordings. The kind string is purely
    // a display label for the target request; the resolver does not enforce
    // it. Color/keyword/tribe restrictions in the oracle text ("green card",
    // "Goblin card", "with cycling") are also lossy at v1.
    private static readonly Regex Pattern = new(
        @"return\s+(?:(?<upto>up\s+to\s+)?(?<n>one|two|three|four|five|six|seven|eight|nine|ten|x)\s+)?(?<t>target\s+(?<kind>(?:[\w-]+(?:\s+(?:or|and)\s+[\w-]+)*)?)\s*cards?\s+(?:[\w\s,-]*?\s+)?from\s+(?:your|a|an\s+opponent'?s?)\s+graveyard)\s+to\s+your\s+hand",
        RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "ReanimateFromGraveyard";
    public BotIntent Intent => BotIntent.Reanimate;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var result = new Dictionary<string, string> { ["kind"] = m.Groups["kind"].Value, ["target"] = LibrarySpellFactory.TargetPhrase(m) ?? "" };
        // #3936 — "up to two target creature cards" (Macabre Waltz) returns
        // up to two (CR 115.1, 601.2c); the count is read, not dropped. An X
        // count keeps the single target it had, and so does a description the
        // target filter cannot enforce ("that share a creature type": the
        // count stays text the template does not account for).
        if (m.Groups["n"].Success && !m.Groups["n"].Value.Equals("x", StringComparison.OrdinalIgnoreCase)
            && !m.Groups["t"].Value.Contains("share", StringComparison.OrdinalIgnoreCase))
        {
            result["n"] = m.Groups["n"].Value.ToLowerInvariant();
            result["upTo"] = m.Groups["upto"].Success ? "1" : "0";
        }
        return result;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        LibrarySpellFactory.ReanimateSpell(ctx.Resolver, @params["kind"],
            @params.TryGetValue("target", out var t) ? t : null,
            count: @params.TryGetValue("n", out var n) ? SpellTemplateHelpers.WordToInt(n) : 1,
            upTo: @params.TryGetValue("upTo", out var u) && u == "1");
}
