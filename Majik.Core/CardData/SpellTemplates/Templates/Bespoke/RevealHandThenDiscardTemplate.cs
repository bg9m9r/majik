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
/// Duress / Coercion / Pilfer / Despise family: "Target opponent reveals their
/// hand. You choose [filter] card from it. That player discards that card."
///
/// Distinct from <see cref="ThoughtseizePatternTemplate"/> which requires the
/// trailing "You lose N life" clause and the "Target player" wording. This one
/// matches the broader Duress shape: "Target opponent", any card-type filter,
/// no mandatory life loss.
///
/// The caster chooses among the cards that match the filter
/// (<see cref="HandCardFilter"/>) while the hand is revealed (CR 701.20), and
/// the card is discarded through <see cref="Majik.Core.Primitives.Fx.DiscardCard"/>
/// (CR 701.9). Trailing rider clauses (Humiliate's "+1/+1 counter",
/// Diplomacy's "lose 2 life if you control a Warrior", etc.) are dropped.
/// </summary>
public sealed class RevealHandThenDiscardTemplate : ISpellTemplate
{
    // Examples:
    //   "Target opponent reveals their hand. You choose a nonland card from it. That player discards that card."
    //   "Target opponent reveals their hand. You choose a noncreature, nonland card from it. That player discards that card."
    //   "Target opponent reveals their hand. You choose a creature or planeswalker card from it. That player discards that card."
    //   "Target opponent reveals their hand. You choose a card from it. That player discards that card."
    private static readonly Regex Pattern = new(
        @"^target\s+(?:opponent|player)\s+reveals\s+their\s+hand\.\s*you\s+choose\s+(?:a|an)\s+(?<filter>[a-z][a-z0-9\s,\-]{0,80}?\s+)?card\s+from\s+it(?:\s+(?<tail>[^.]{0,80}?))?\.\s*that\s+player\s+discards\s+that\s+card\.",
        RegexOptions.IgnoreCase);

    public int Priority => 95;
    public string Name => "RevealHandThenDiscard";
    public BotIntent Intent => BotIntent.Discard;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var filter = m.Groups["filter"].Success ? m.Groups["filter"].Value.Trim() : "";
        var tail = m.Groups["tail"].Success ? m.Groups["tail"].Value.Trim() : "";
        if (!HandCardFilter.IsSupported(filter, tail)) return null;
        var @params = new Dictionary<string, string> { ["filter"] = filter };
        if (tail.Length > 0) @params["tail"] = tail;
        return @params;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        DuressSpell(ctx.Resolver, ctx.EventBus,
            HandCardFilter.Parse(@params.GetValueOrDefault("filter", ""), @params.GetValueOrDefault("tail", ""))
                ?? (_ => true));

    private static SpellDefinition DuressSpell(
        Func<object, object> resolver,
        Majik.Core.Events.IEventBus? eventBus,
        Func<ICard, bool> eligible) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Opponent()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("reveal-hand-then-discard", async ctx =>
            {
                if (target is not Player tp) return;
                // CR 701.20 — "Target opponent reveals their hand": shown to
                // every player while the spell resolves, including while the
                // caster chooses.
                using var revealedHand = RevealHelper.RevealHand(eventBus, tp, "RevealHandThenDiscard");
                var pick = await HandChoice.ChooseAsync(ctx, tp, eligible).ConfigureAwait(false);
                if (pick is null) return;
                // CR 701.9 — "that player discards that card": the central
                // discard chokepoint fires the discard event (madness etc.).
                Majik.Core.Primitives.Fx.DiscardCard(tp, pick, wasCost: false, eventBus);
            }) };
        });
}
