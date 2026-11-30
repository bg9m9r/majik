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

    public bool Execute(SbaContext ctx)
    {
        var groups = ctx.Permanents
            .Where(p => p.Zone == ZoneType.Battlefield)
            // CR 205.4 — the EFFECTIVE supertype set, so a permanent that "is
            // legendary" through a layer-4 grant (the Ring-bearer) counts, and
            // stops counting when the grant ends.
            .Where(p => p.HasEffectiveSupertype(CardSupertype.Legendary))
            .GroupBy(p => (Name: p.GetEffectiveName(), p.Controller))
            .Where(g => g.Count() > 1)
            .ToList();
        if (groups.Count == 0) return false;

        // CR 704.3 — every choice is made, then the losers move together.
        var losers = new List<Permanent>();
        foreach (var group in groups)
        {
            var ranked = RankToKeep(group);
            var keep = ChooseToKeep(group.Key.Controller, group.Key.Name, ranked);
            losers.AddRange(ranked.Where(p => !ReferenceEquals(p, keep)));
        }

        foreach (var perm in losers)
        {
            if (ctx.ZoneService != null) ctx.ZoneService.MoveCardTo(perm, ZoneType.Graveyard);
            else perm.SetZone(ZoneType.Graveyard);

            ctx.EventBus?.Publish(new StateBasedActionExecutedEvent(
                $"Legend rule: {perm.Name} put into graveyard (controlled by {perm.Controller?.Name})"));
        }
        return true;
    }

    /// <summary>The prompt's description, shown to the controller.</summary>
    public static string Question(string name) =>
        $"Legend rule: choose the {name} to keep; the others go to the graveyard";

    /// <summary>
    /// The same-named legends best first: the most counters (loyalty counts,
    /// -1/-1 counters count against), then untapped, then without summoning
    /// sickness, then the oldest (CR 613.7d timestamp).
    /// </summary>
    public static IReadOnlyList<Permanent> RankToKeep(IEnumerable<Permanent> legends) =>
        legends
            .OrderByDescending(CounterScore)
            .ThenBy(p => p.IsTapped)
            .ThenBy(p => p.HasSummoningSickness)
            .ThenBy(p => p.EnteredBattlefieldTimestamp ?? DateTime.MaxValue)
            .ToList();

    private static int CounterScore(Permanent p)
    {
        var score = 0;
        foreach (var (type, n) in p.Counters.All)
        {
            if (type == CounterType.Loyalty) continue;
            score += type == CounterType.MinusOneMinusOne || type == CounterType.MinusZeroMinusOne ? -n : n;
        }
        if (p is Planeswalker pw) score += pw.Loyalty;
        return score;
    }

    /// <summary>
    /// Ask the controller's agent which to keep. No agent (a rules test with
    /// no seats) or an answer outside the candidates keeps the first ranked.
    /// </summary>
    private static Permanent ChooseToKeep(Player? controller, string name, IReadOnlyList<Permanent> ranked)
    {
        var agent = controller is null ? null : AgentRegistry.Get(controller);
        if (agent is null) return ranked[0];

        var request = new ChoiceRequest(
            ChoiceKind.PickOne, Question(name), Min: 1, Max: 1,
            Candidates: ranked.Cast<object>().ToList());
        // The SBA pass is synchronous; the seat answers on its own thread, as
        // the resolution-time prompts of sacrifice effects do.
        var picked = agent.ChooseAsync(null!, request).GetAwaiter().GetResult();
        return picked.Count > 0 && picked[0] is Permanent p && ranked.Any(r => ReferenceEquals(r, p))
            ? p
            : ranked[0];
    }
}
