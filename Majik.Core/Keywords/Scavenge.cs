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
/// CR 702.97 — scavenge, one mechanism for every card that prints it
/// (<see cref="ZoneKeywords"/> adds it from the keyword line).
/// <para>"Scavenge [cost]" means "[Cost], Exile this card from your
/// graveyard: Put a number of +1/+1 counters equal to this card's power on
/// target creature. Activate only as a sorcery" (CR 702.97a). It works only
/// while the card is in a graveyard (CR 113.6) and is offered there with the
/// priority actions (<see cref="ActivationZone"/>). The number is the power
/// of the card as it was exiled.</para>
/// </summary>
public static class Scavenge
{
    /// <summary>The printed name of the ability.</summary>
    public const string Keyword = "Scavenge";

    /// <summary>The scavenge ability of <paramref name="card"/> for
    /// <paramref name="costs"/> and exiling the card from the graveyard.
    /// <paramref name="label"/> is the keyword as printed.</summary>
    public static ActivatedAbility Build(Permanent card, Player owner, IReadOnlyList<ICost> costs, string label)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(costs);

        var counters = Effect.WithContext(
            $"{label}: put +1/+1 counters equal to this card's power on target creature", PutCounters);
        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: [.. costs, new ExileSelfFromGraveyardCost(card)],
            effects: [counters],
            targetRequests: [TargetRequest.For(TargetSpec.Creature()) with { Intent = BotIntent.Buff }],
            // CR 702.97a — "Activate only as a sorcery."
            sorcerySpeed: true,
            rebindSafe: true)
        {
            Label = label,
            KeywordName = Keyword,
            ActivatedFrom = ZoneType.Graveyard,
        };
    }

    private static void PutCounters(ResolutionContext ctx)
    {
        if (ctx.Source is not { } card) return;
        if (ctx.ChosenTargets.Count == 0 || ctx.ChosenTargets[0].Count == 0) return;
        if (ctx.ChosenTargets[0][0] is not Permanent target || !CurrentTypes.IsCreatureOnBattlefield(target)) return;
        var power = ctx.SourceView(card).Power;
        if (power <= 0) return;
        CountersService.Add(target, CounterType.PlusOnePlusOne, power,
            ResolvingGame.Replacements(ctx), ResolvingGame.EventBus(ctx, null));
    }
}
