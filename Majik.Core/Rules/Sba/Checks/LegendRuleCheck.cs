using Majik.Core.Decisions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>
/// CR 704.5j, the legend rule: a player who controls two or more legendary
/// permanents with the same name chooses one of them, and the rest are put
/// into their owners' graveyards. A legendary planeswalker is a legendary
/// permanent like any other (the planeswalker uniqueness rule is gone).
/// <list type="bullet">
/// <item>The controller is asked through their agent (a <see cref="ChoiceKind.PickOne"/>
/// prompt over the same-named permanents). The candidates are offered best
/// first (<see cref="RankToKeep"/>), so an agent that takes the first
/// candidate (the bots, or a seat with no agent) keeps the one with the most
/// counters, then an untapped one, then one without summoning sickness, then
/// the oldest.</item>
/// <item>"Same name" is the effective name (CR 201.2, 707.2), so a copy or a
/// token copy of a legend counts; "legendary" is the effective supertype
/// (CR 205.4), so a granted or copied supertype counts.</item>
/// <item>Every controller chooses first, then all the others go to the
/// graveyard at the same time (CR 704.3). This is neither a sacrifice nor a
/// destruction: indestructible and regeneration do not apply. The move goes
/// through the zone service, so replacements apply and "dies" triggers fire
/// once each.</item>
/// </list>
/// The world rule (CR 704.5k) is not implemented: no Modern-legal card has
/// the world supertype.
/// </summary>
public sealed class LegendRuleCheck : IStateBasedActionCheck
{
    public string Name => "LegendRule";

    public async ValueTask<bool> ExecuteAsync(SbaContext ctx)
    {
        // Rule 704.3: freeze every offer before any decision, then commit all departures in the SBA batch.
        var byController = ctx.Permanents.Where(p => p.Zone == ZoneType.Battlefield
            && p.HasEffectiveSupertype(CardSupertype.Legendary)).ToLookup(p => p.Controller);
        var controllers = Services.ApnapOrdering.PlayersThisTurn(ctx.Players).Cast<Player?>()
            .Concat(byController.Select(g => g.Key)).Distinct();
        var offers = controllers
            .Select(player => (player, offer: LegendConflictOffer.For(byController[player])))
            .Where(pair => pair.offer.Pairs.Count != 0).ToList();
        var losers = new List<Permanent>();
        foreach (var (controller, offer) in offers)
        {
            var decisions = controller is null ? null : PlayerDecisions.Of(controller);
            var request = offer.Choice();
            var answer = controller is not null && decisions!.IsSeated(controller)
                ? await decisions.Ask(DeclarativeChoice.Of(controller, null, request)).ConfigureAwait(false)
                : offer.RankedAnswer();
            losers.AddRange(offer.Candidates.Except(answer.OfType<Permanent>()));
        }
        foreach (var perm in losers)
        {
            ctx.PutIntoGraveyard(perm, $"Legend rule: {perm.Name} put into graveyard (controlled by {perm.Controller?.Name})");
        }
        return losers.Count > 0;
    }

    /// <summary>The prompt's description, shown to the controller.</summary>
    public static string Question(string name) =>
        $"Legend rule: choose the {name} to keep; the others go to the graveyard";

    /// <summary>
    /// The same-named legends best first: the most counters (loyalty counts,
    /// -1/-1 counters count against), then untapped, then without summoning
    /// sickness, then the oldest (CR 613.7 timestamp).
    /// </summary>
    public static IReadOnlyList<Permanent> RankToKeep(IEnumerable<Permanent> legends) =>
        legends
            .OrderByDescending(CounterScore)
            .ThenBy(p => p.IsTapped)
            .ThenBy(p => p.HasSummoningSickness)
            .ThenBy(p => p.Timestamp)
            .ToList();

    private static int CounterScore(Permanent p)
    {
        var score = 0;
        foreach (var (type, n) in p.Counters.All)
        {
            if (type == CounterType.Loyalty) continue;
            score += type == CounterType.MinusOneMinusOne || type == CounterType.MinusZeroMinusOne ? -n : n;
        }
        score += p.GetEffectiveLoyalty() ?? 0;
        return score;
    }
}
