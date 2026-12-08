using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// #3936 — "Discard N cards", said of the spell's controller. The player
/// discarding chooses the cards (CR 701.9b), one at a time, asked of their
/// seat in the resolving game; with fewer cards in hand they discard them all
/// (CR 609.3). Each card goes through <see cref="Fx.DiscardCard"/> with the
/// resolving game's event bus, so "whenever you discard" triggers and madness
/// see it.
/// </summary>
public sealed class CasterDiscardsEffect(int count, Player caster) : IEffect
{
    public string Description => $"discard {count}";

    public async ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        var player = ResolvingGame.PlayerFor(ctx, caster);
        var agent = ctx.AgentFor(player);
        var bus = ResolvingGame.EventBus(ctx, null);
        for (var i = 0; i < count; i++)
        {
            var hand = player.Zones.Hand.GetCards().ToList();
            if (hand.Count == 0) return;
            // The discard is not optional (CR 701.9a, 609.3): the question
            // allows no decline, and with nobody to answer the last card goes.
            var pick = hand[^1];
            if (agent is not null)
            {
                pick = (await Majik.Core.Decisions.AgentDecisions.Of(agent).Ask(
                    new Majik.Core.Decisions.ChooseOne<ICard>(
                        player,
                        new Majik.Core.Decisions.DecisionContext(Majik.Core.Decisions.DecisionReason.FromHand)
                        {
                            Intent = BotIntent.DiscardCost,
                            Chooser = player,
                        },
                        hand)
                    {
                        Suggested = hand[^1],
                    },
                    ctx.Ct).ConfigureAwait(false))!;
            }
            Fx.DiscardCard(player, pick, wasCost: false, bus);
        }
    }

    /// <summary>The spell that only does this.</summary>
    public static SpellDefinition Spell(int count, Player caster)
    {
        IReadOnlyList<IEffect> effects = new IEffect[] { new CasterDiscardsEffect(count, caster) };
        return new SpellDefinition(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: _ => effects);
    }
}
