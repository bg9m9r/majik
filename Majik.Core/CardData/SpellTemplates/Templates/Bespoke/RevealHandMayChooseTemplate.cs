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
/// May-choose variant of the Duress family:
///
///   "Target opponent reveals their hand. You may choose [filter] card from
///    it. If you do, that player (discards|exiles) that card.
///    [If you don't, ...]"
///
/// Cards: Binding Negotiation, Nightsnare, Reckoner Shakedown, Specter's
/// Shriek, Traumatic Revelation.
///
/// The caster chooses among the cards matching the filter while the hand is
/// revealed (CR 701.20) and may decline (CR 608.2d). A discard goes through
/// <see cref="Majik.Core.Primitives.Fx.DiscardCard"/> (CR 701.9). Trailing
/// "If you don't" riders and riders on the "If you do" path are dropped.
/// </summary>
public sealed class RevealHandMayChooseTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"^target\s+opponent\s+reveals\s+their\s+hand\.\s*you\s+may\s+choose\s+(?:a|an)\s+(?<filter>[a-z][a-z0-9\s,\-]{0,80}?\s+)?card\s+from\s+it\.\s*if\s+you\s+do,\s*(?:that\s+player|they)\s+(?<verb>discards?|exiles?)\s+(?:it|that\s+card)\.",
        RegexOptions.IgnoreCase);

    public int Priority => 95;
    public string Name => "RevealHandMayChoose";
    public BotIntent Intent => BotIntent.Discard | BotIntent.Removal;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        var filter = m.Groups["filter"].Success ? m.Groups["filter"].Value.Trim() : "";
        if (!HandCardFilter.IsSupported(filter)) return null;
        var verb = m.Groups["verb"].Value.ToLowerInvariant();
        // Normalise: "discards" → "discard", "exiles" → "exile".
        verb = verb.TrimEnd('s');
        return new Dictionary<string, string> { ["verb"] = verb, ["filter"] = filter };
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var verb = @params.GetValueOrDefault("verb", "discard");
        var toExile = verb == "exile";
        var eligible = HandCardFilter.Parse(@params.GetValueOrDefault("filter", "")) ?? (_ => true);
        var resolver = ctx.Resolver;
        var eventBus = ctx.EventBus;
        return new SpellDefinition(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: new[] { TargetRequest.For(TargetSpec.Opponent()) },
            EffectFactory: p =>
            {
                var target = resolver(p.Targets[0][0]);
                return new IEffect[] { new Effect($"reveal-hand-may-choose-{verb}", async ctx =>
                {
                    if (target is not Player tp) return;
                    // CR 701.20 — the hand stays revealed while the caster
                    // makes the "may choose" decision.
                    using var revealedHand = RevealHelper.RevealHand(eventBus, tp, "RevealHandMayChoose");
                    var cards = tp.Zones.Hand.GetCards().Where(eligible).ToList();
                    var pick = await HandChoice.ChooseAmongAsync(ctx, tp, cards, optional: true).ConfigureAwait(false);
                    if (pick is null) return;
                    if (toExile) await Majik.Core.Primitives.Fx.MoveToExileAsync(pick, ctx).ConfigureAwait(false);
                    else Majik.Core.Primitives.Fx.DiscardCard(tp, pick, wasCost: false, eventBus);
                }) };
            });
    }
}
