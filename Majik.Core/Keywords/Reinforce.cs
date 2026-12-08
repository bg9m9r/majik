using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.77 — reinforce, one mechanism for every card that prints it
/// (<see cref="ZoneKeywords"/> adds it from the keyword line).
/// <para>"Reinforce N—[cost]" means "[Cost], Discard this card: Put N +1/+1
/// counters on target creature" (CR 702.77a). It works only while the card
/// is in a player's hand (CR 113.6), is offered there with the priority
/// actions (<see cref="ActivationZone"/>), and can be activated whenever its
/// owner has priority. "Reinforce X—{X}…" puts X counters, X being the value
/// chosen for the cost (CR 107.3a).</para>
/// </summary>
public static class Reinforce
{
    /// <summary>The printed name of the ability.</summary>
    public const string Keyword = "Reinforce";

    /// <summary>The reinforce ability of <paramref name="card"/> for
    /// <paramref name="costs"/> and discarding the card.
    /// <paramref name="amount"/> is N; null for "Reinforce X".
    /// <paramref name="label"/> is the keyword as printed.</summary>
    public static ActivatedAbility Build(ICard card, Player owner, IReadOnlyList<ICost> costs, int? amount, string label)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(costs);

        var counters = Effect.WithContext(
            $"{label}: put +1/+1 counters on target creature",
            ctx => PutCounters(ctx, amount));
        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: [.. costs, new DiscardSelfCost(card)],
            effects: [counters],
            targetRequests: [TargetRequest.For(TargetSpec.Creature()) with { Intent = BotIntent.Buff }],
            rebindSafe: true)
        {
            Label = label,
            KeywordName = Keyword,
            ActivatedFrom = ZoneType.Hand,
        };
    }

    private static void PutCounters(ResolutionContext ctx, int? amount)
    {
        if (ctx.ChosenTargets.Count == 0 || ctx.ChosenTargets[0].Count == 0) return;
        if (ctx.ChosenTargets[0][0] is not Permanent target || !CurrentTypes.IsCreatureOnBattlefield(target)) return;
        var n = amount ?? ctx.ChosenX ?? 0;
        if (n <= 0) return;
        CountersService.Add(target, CounterType.PlusOnePlusOne, n,
            ResolvingGame.Replacements(ctx), ResolvingGame.EventBus(ctx, null));
    }
}
