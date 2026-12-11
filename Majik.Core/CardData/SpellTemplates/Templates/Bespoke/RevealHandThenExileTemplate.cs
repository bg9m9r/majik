using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>
/// Castigate / Pick the Brain / Aggressive Negotiations / Check for Traps
/// family: "Target opponent reveals their hand. You choose [filter] card from
/// it[ and exile that card | . Exile that card]."
///
/// Sister template to <see cref="RevealHandThenDiscardTemplate"/> — same shape,
/// just exile instead of discard. The "graveyard or hand" wording (Psychic
/// Intrusion, Covetous Urge, …) belongs to
/// <see cref="RevealHandGraveOrHandExileTemplate"/>; Agonizing Remorse's
/// "a nonland card from it or a card from their graveyard" is handled here.
///
/// The caster chooses among the matching cards while the hand is revealed
/// (CR 701.20). Trailing rider clauses (Aggressive Negotiations' +1/+1
/// counter, Soul Search's Spirit token, Check for Traps' life rider, Pick the
/// Brain's delirium clause) are dropped.
/// </summary>
public sealed class RevealHandThenExileTemplate : ISpellTemplate
{
    // Two shapes:
    //   "...You choose a nonland card from it and exile that card."
    //   "...You choose a nonland card from it. Exile that card."
    // The clause between "card from it" and the exile may qualify the choice:
    // "with mana value 4 or greater" (Appetite for Brains) or "or a card from
    // their graveyard" (Agonizing Remorse).
    private static readonly Regex Pattern = new(
        @"^target\s+(?:opponent|player)\s+reveals\s+their\s+hand\.\s*you\s+choose\s+(?:a|an)\s+(?<filter>[a-z][a-z0-9\s,\-]{0,80}?\s+)?card\s+from\s+it(?:\s+(?<tail>[^.]{0,80}?))?(?:\s+and\s+exile\s+that\s+card|\.\s*exile\s+that\s+card)\.",
        RegexOptions.IgnoreCase);

    private static readonly Regex OrGraveyardTail = new(
        @"^or\s+a\s+card\s+from\s+(?:their|that\s+player'?s)\s+graveyard$",
        RegexOptions.IgnoreCase);

    public int Priority => 95;
    public string Name => "RevealHandThenExile";
    public BotIntent Intent => BotIntent.Discard;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var filter = m.Groups["filter"].Success ? m.Groups["filter"].Value.Trim() : "";
        var tail = m.Groups["tail"].Success ? m.Groups["tail"].Value.Trim() : "";
        var @params = new Dictionary<string, string> { ["filter"] = filter };
        if (OrGraveyardTail.IsMatch(tail))
        {
            @params["graveyard"] = "any";
            tail = "";
        }
        if (!HandCardFilter.IsSupported(filter, tail)) return null;
        if (tail.Length > 0) @params["tail"] = tail;
        return @params;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        CastigateSpell(ctx.Resolver, ctx.EventBus,
            HandCardFilter.Parse(@params.GetValueOrDefault("filter", ""), @params.GetValueOrDefault("tail", ""))
                ?? (_ => true),
            orAnyGraveyardCard: @params.ContainsKey("graveyard"));

    private static SpellDefinition CastigateSpell(
        Func<object, object> resolver,
        Majik.Core.Events.IEventBus? eventBus,
        Func<ICard, bool> eligible,
        bool orAnyGraveyardCard) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Opponent()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("reveal-hand-then-exile", async ctx =>
            {
                if (target is not Player tp) return;
                // CR 701.20 — "Target opponent reveals their hand": shown to
                // every player while the caster chooses.
                using var revealedHand = RevealHelper.RevealHand(eventBus, tp, "RevealHandThenExile");
                var cards = tp.Zones.Hand.GetCards().Where(eligible).ToList();
                if (orAnyGraveyardCard) cards.AddRange(tp.Zones.Graveyard.GetCards());
                var pick = await HandChoice.ChooseAmongAsync(ctx, tp, cards, optional: false).ConfigureAwait(false);
                if (pick is null) return;
                await Majik.Core.Primitives.Fx.MoveToExileAsync(pick, ctx).ConfigureAwait(false);
            }) };
        });
}
