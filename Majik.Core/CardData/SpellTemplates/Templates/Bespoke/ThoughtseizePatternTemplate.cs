using Majik.Core.Primitives;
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

public sealed class ThoughtseizePatternTemplate : ISpellTemplate
{
    // "Target player reveals their hand. You choose a nonland card from it.
    //  That player discards that card. You lose N life." (Thoughtseize template)
    private static readonly Regex Pattern = new(
        @"target\s+player\s+reveals\s+their\s+hand\.\s*you\s+choose\s+a\s+nonland\s+card\s+from\s+it\.\s*that\s+player\s+discards\s+that\s+card\.\s*you\s+lose\s+(?<life>\d+|one|two|three|four|five|six|seven|eight|nine|ten)\s+life",
        RegexOptions.IgnoreCase);

    public int Priority => 100;
    public string Name => "ThoughtseizePattern";
    public BotIntent Intent => BotIntent.Discard;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success
            ? new Dictionary<string, string> { ["life"] = m.Groups["life"].Value }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        ThoughtseizeSpell(ctx.Caster, ctx.Resolver, SpellTemplateHelpers.WordToInt(@params["life"]), ctx.EventBus);

    /// <summary>
    /// Thoughtseize template (v1 — deterministic pick: first non-land card in target's hand).
    /// Real Thoughtseize lets the caster choose; v1 simplification picks deterministically.
    /// Caster loses <paramref name="lifeLoss"/> life after the discard.
    /// </summary>
    private static SpellDefinition ThoughtseizeSpell(
        Player caster,
        Func<object, object> resolver,
        int lifeLoss,
        Majik.Core.Events.IEventBus? eventBus) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Player()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("thoughtseize", async ctx =>
            {
                var you = ctx.YouOf(caster);
                if (target is not Player tp) return;
                // CR 701.20 — "Target player reveals their hand": the whole
                // hand is shown to every player while the spell resolves,
                // including while the caster chooses.
                using var revealedHand = RevealHelper.RevealHand(eventBus, tp, "Thoughtseize");
                // "You choose a nonland card from it. That player discards
                // that card."
                var pick = await HandChoice.ChooseAsync(ctx, tp,
                    c => !c.HasType(Majik.Core.Cards.Types.CardType.Land)).ConfigureAwait(false);
                if (pick != null) Majik.Core.Primitives.Fx.DiscardCard(tp, pick, wasCost: false, eventBus);
                Fx.LoseLife(you, lifeLoss);
            }) };
        });
}
