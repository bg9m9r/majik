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
/// Inquisition of Kozilek family: "Target player reveals their hand. You choose
/// a nonland card from it with mana value N or less. That player discards that
/// card." Distinct from <see cref="ThoughtseizePatternTemplate"/> (no life-loss
/// clause) and from <see cref="RevealHandThenDiscardTemplate"/> (which ignores
/// the mana-value cap — Inquisition's defining differentiator vs. Thoughtseize).
///
/// Priority is set above <see cref="RevealHandThenDiscardTemplate"/>'s 95 so this
/// shape claims the bind before the generic Duress template (which would
/// silently drop the mv filter and pick the first non-land card regardless).
///
/// v1 stub: deterministic pick — the first non-land card in the target's hand
/// whose mana value is &lt;= the captured cap. If no card in hand satisfies the
/// cap, no discard occurs (mirrors CR 701.16 "if no card can be chosen").
/// </summary>
public sealed class InquisitionOfKozilekPatternTemplate : ISpellTemplate
{
    // Examples:
    //   "Target player reveals their hand. You choose a nonland card from it with mana value 3 or less. That player discards that card."
    private static readonly Regex Pattern = new(
        @"target\s+(?:player|opponent)\s+reveals\s+their\s+hand\.\s*you\s+choose\s+a\s+nonland\s+card\s+from\s+it\s+with\s+mana\s+value\s+(?<cap>\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+or\s+less\.\s*that\s+player\s+discards\s+that\s+card\.",
        RegexOptions.IgnoreCase);

    public int Priority => 100;
    public string Name => "InquisitionOfKozilekPattern";
    public BotIntent Intent => BotIntent.Discard;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success
            ? new Dictionary<string, string> { ["cap"] = m.Groups["cap"].Value }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        InquisitionSpell(ctx.Resolver, SpellTemplateHelpers.WordToInt(@params["cap"]), ctx.EventBus);

    /// <summary>
    /// v1 stub: deterministic pick — first non-land card in target's hand with
    /// mana value &lt;= <paramref name="cap"/>. No life loss (the Thoughtseize
    /// differentiator).
    /// </summary>
    private static SpellDefinition InquisitionSpell(
        Func<object, object> resolver,
        int cap,
        Majik.Core.Events.IEventBus? eventBus) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Player()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("inquisition-of-kozilek", async ctx =>
            {
                if (target is not Player tp) return;
                // CR 701.20 — "Target player reveals their hand": shown to
                // every player while the spell resolves.
                using var revealedHand = RevealHelper.RevealHand(eventBus, tp, "InquisitionOfKozilekPattern");
                // "You choose a nonland card from it with mana value <cap>
                // or less. That player discards that card."
                var pick = await HandChoice.ChooseAsync(ctx, tp, c =>
                    c is Card card
                    && !card.HasType(Majik.Core.Cards.Types.CardType.Land)
                    && card.ManaCostValue.TotalValue <= cap).ConfigureAwait(false);
                if (pick != null) Majik.Core.Primitives.Fx.DiscardCard(tp, pick, wasCost: false, eventBus);
            }) };
        });
}
