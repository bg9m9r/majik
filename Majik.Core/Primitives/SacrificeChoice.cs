using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Primitives;

/// <summary>
/// CR 701.21a / 115.1 — "sacrifice a [kind]" as an instruction: the player
/// chooses which of their own permanents of that kind to sacrifice. It is a
/// choice, not a target. Asked through the agent's choice prompt
/// (<see cref="ChoiceKind.PickOne"/>); with no agent (a direct-resolution
/// test) the supplied resolver decides, else the first eligible permanent.
/// </summary>
public static class SacrificeChoice
{
    /// <summary>The permanents <paramref name="player"/> could sacrifice.</summary>
    public static IReadOnlyList<Permanent> Eligible(Player player, Func<Permanent, bool> kind) =>
        player.Zones.Battlefield.GetCards().OfType<Permanent>().Where(kind).ToList();

    /// <summary>
    /// Ask <paramref name="player"/> which permanent of the kind to sacrifice.
    /// Returns null when none is eligible or the resolver declines. The
    /// prompt carries <see cref="BotIntent.Sacrifice"/> and lists the
    /// candidates least valuable first (<see cref="SacrificeTradePolicy"/>),
    /// so a bot gives up its least valuable permanent.
    /// </summary>
    public static async ValueTask<Permanent?> ChooseAsync(
        ResolutionContext rc,
        Player player,
        Func<Permanent, bool> kind,
        string description,
        BotIntent intent = BotIntent.Sacrifice,
        Func<Permanent?>? resolver = null)
    {
        var eligible = SacrificeTradePolicy.LeastValuableFirst(Eligible(player, kind));
        if (eligible.Count == 0) return null;
        var agent = rc.Agent ?? AgentRegistry.Get(player);
        if (agent is null || rc.Game is null)
        {
            // A supplied resolver decides, and null from it declines; with
            // none, the first eligible permanent.
            if (resolver is null) return eligible[0];
            var resolved = resolver();
            return resolved is not null && eligible.Contains(resolved) ? resolved : null;
        }
        var chosen = await agent.ChooseAsync(rc.Game, new ChoiceRequest(
            Kind: ChoiceKind.PickOne,
            Description: description,
            Min: 1,
            Max: 1,
            Candidates: eligible.Cast<object>().ToList(),
            Intent: intent | BotIntent.Sacrifice,
            Optional: false), rc.Ct).ConfigureAwait(false);
        return chosen.OfType<Permanent>().FirstOrDefault(p => p.Zone == ZoneType.Battlefield);
    }
}
