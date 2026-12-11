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
/// Graveyard-or-hand exile variant of the Duress shape — chooses from a wider
/// source pool than <see cref="RevealHandThenExileTemplate"/>:
///
///   "Target opponent reveals their hand. You choose [filter] card from that
///    player's graveyard or hand and exile it."
///
/// Cards: Covetous Urge, Memory Leak, Never Happened, Psychic Intrusion.
///
/// The caster chooses among the matching cards in that player's hand and
/// graveyard while the hand is revealed (CR 701.20). The trailing "You may
/// cast that card…" rider (Covetous Urge, Psychic Intrusion) is dropped.
/// </summary>
public sealed class RevealHandGraveOrHandExileTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"^target\s+opponent\s+reveals\s+their\s+hand\.\s*you\s+choose\s+(?:a|an)\s+(?<filter>[a-z][a-z0-9\s,\-]{0,40}?\s+)?card\s+from\s+(?:that\s+player'?s|their)\s+graveyard\s+or\s+hand\s+and\s+exile\s+it\.",
        RegexOptions.IgnoreCase);

    public int Priority => 95;
    public string Name => "RevealHandGraveOrHandExile";
    public BotIntent Intent => BotIntent.Discard | BotIntent.Removal;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var filter = m.Groups["filter"].Success ? m.Groups["filter"].Value.Trim() : "";
        if (!HandCardFilter.IsSupported(filter)) return null;
        return new Dictionary<string, string> { ["filter"] = filter };
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var resolver = ctx.Resolver;
        var eventBus = ctx.EventBus;
        var eligible = HandCardFilter.Parse(@params.GetValueOrDefault("filter", "")) ?? (_ => true);
        return new SpellDefinition(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: new[] { TargetRequest.For(TargetSpec.Opponent()) },
            EffectFactory: p =>
            {
                var target = resolver(p.Targets[0][0]);
                return new IEffect[] { new Effect("reveal-hand-grave-or-hand-exile", async ctx =>
                {
                    if (target is not Player tp) return;
                    // CR 701.20 — the hand is revealed while the caster
                    // chooses from it and the (public) graveyard.
                    using var revealedHand = RevealHelper.RevealHand(eventBus, tp, "RevealHandGraveOrHandExile");
                    var cards = tp.Zones.Hand.GetCards().Concat(tp.Zones.Graveyard.GetCards())
                        .Where(eligible).ToList();
                    var pick = await HandChoice.ChooseAmongAsync(ctx, tp, cards, optional: false).ConfigureAwait(false);
                    if (pick is null) return;
                    await Majik.Core.Primitives.Fx.MoveToExileAsync(pick, ctx).ConfigureAwait(false);
                }) };
            });
    }
}
