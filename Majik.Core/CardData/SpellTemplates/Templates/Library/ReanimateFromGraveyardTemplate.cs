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
    // The captured phrase is the target request's description: the engine's
    // pool honours whose graveyard it names and the card's type, subtype,
    // colour and mana value words, and nothing else (see Unenforceable).
    private static readonly Regex Pattern = new(
        @"return\s+(?:(?<upto>up\s+to\s+)?(?<n>one|two|three|four|five|six|seven|eight|nine|ten|x)\s+)?(?<t>target\s+(?<kind>(?:[\w-]+(?:\s+(?:or|and)\s+[\w-]+)*)?)\s*cards?\s+(?:[\w\s,-]*?\s+)?from\s+(?:your|a|an\s+opponent'?s?)\s+graveyard)\s+to\s+your\s+hand",
        RegexOptions.IgnoreCase);

    /// <summary>A restriction the target pool does not enforce: a relation
    /// between the targets ("that share a creature type") or a "with …" that
    /// is not mana value ("with cycling").</summary>
    private static readonly Regex Unenforceable = new(@"\bshares?\b|\bwith\s+(?!mana\s+value\b)", RegexOptions.IgnoreCase);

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
        // target pool cannot enforce: the count stays text the template does
        // not account for, so the spell is refused (#3538).
        if (m.Groups["n"].Success && !m.Groups["n"].Value.Equals("x", StringComparison.OrdinalIgnoreCase)
            && !Unenforceable.IsMatch(m.Groups["t"].Value))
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
