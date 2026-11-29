using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Library;

/// <summary>
/// "Return target [kind] card from your graveyard to the battlefield."
/// — true reanimation (Animate Dead, Reanimate, Zombify, etc).
/// Distinct from <see cref="ReanimateFromGraveyardTemplate"/>: that
/// returns to <em>hand</em> (Raise Dead style); this template returns
/// to <em>battlefield</em>.
///
/// Routes the graveyard→battlefield move through
/// <see cref="Majik.Core.Services.ZoneService"/> when one is wired into
/// the bind context, so ETB triggers fire on the reanimated permanent
/// (CR 603.6a) and ETB replacement effects (CR 614) are consulted.
/// Falls back to direct zone mutation (no ETB triggers / replacements)
/// when no ZoneService is available — preserves legacy callers that
/// build a SpellBindContext without one. Caster takes control of the
/// reanimated permanent per CR 110.2; owner is unchanged.
/// </summary>
public sealed class ReanimateToBattlefieldTemplate : ISpellTemplate
{
    // Mirrors the broadening done on ReanimateFromGraveyardTemplate. Accepts
    // "up to N", "X target", "any number of target", plural "cards",
    // multi-token kinds (artifact or enchantment, creature or Vehicle,
    // permanent, non-Aura enchantment, etc), and trailing inline filters
    // (mana value clauses, "with different names", "with total power N or
    // less", etc). Runtime stub reanimates ONE chosen target — v1
    // simplification for multi-target wordings. Mana-value / power / name
    // restrictions are lossy at v1.
    // Accepts both wordings:
    //   "Return target [kind] card from [scope] graveyard to the battlefield…"
    //   "Put target [kind] card from a graveyard onto the battlefield…"
    // (Necromantic Summons, Rise from the Grave, Vat Emergence use "put…onto".)
    private static readonly Regex Pattern = new(
        @"(?:return|put)\s+(?:(?:up\s+to\s+|any\s+number\s+of\s+)?(?:one|two|three|four|five|six|seven|eight|nine|ten|x)\s+)?(?<t>target\s+(?<kind>(?:[\w-]+(?:\s+(?:or|and)\s+[\w-]+)*)?)\s*cards?\s+(?:[\w\s,-]*?\s+)?from\s+(?:your|a|an\s+opponent'?s?)\s+graveyard)\s+(?:to|onto)\s+the\s+battlefield",
        RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "ReanimateToBattlefield";
    public BotIntent Intent => BotIntent.Reanimate;

    private static readonly Regex DelayedClause = new(
        @"\bat\s+(?:the\s+beginning\s+of\s+(?:the\s+)?next\b|end\s+of\s+turn\b)",
        RegexOptions.IgnoreCase);

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        // A delayed clause ("Sacrifice that creature at the beginning of the
        // next end step", Footsteps of the Goryo) is not something this
        // template does: leave the card unbound rather than castable without
        // it (#3822 binds the family).
        if (DelayedClause.IsMatch(oracleText)) return null;
        var m = Pattern.Match(oracleText);
        return m.Success
            ? new Dictionary<string, string> { ["kind"] = m.Groups["kind"].Value, ["target"] = LibrarySpellFactory.TargetPhrase(m) ?? "" }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        LibrarySpellFactory.ReanimateToBattlefieldSpell(
            ctx.Caster, ctx.Resolver, @params.TryGetValue("kind", out var k) ? k : "", ctx.Zones,
            @params.TryGetValue("target", out var t) ? t : null);
}
