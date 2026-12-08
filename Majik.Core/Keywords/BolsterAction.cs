using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.39 — bolster N, the one entry point of the action.
/// <para>
/// CR 701.39a — "Choose a creature you control with the least toughness or
/// tied for least toughness among creatures you control. Put N +1/+1 counters
/// on that creature."
/// </para>
/// <list type="bullet">
/// <item>A creature is a permanent that is one right now, and its toughness is
/// its toughness right now (CR 613.4): counters and effects count, so the
/// creature with the least printed toughness is not always the one.</item>
/// <item>Bolster targets nothing (CR 115.10a): the creature is chosen as the
/// instruction is carried out, so one with hexproof, shroud or protection can
/// be chosen, and nobody can respond once it is known.</item>
/// <item>The choice is the player's only among creatures tied for the least
/// toughness; with one such creature there is nothing to choose.</item>
/// <item>The counters go through the counter funnel, so replacement effects
/// apply and "one or more counters are put on" triggers see them.</item>
/// <item>A player who controls no creature bolsters all the same: nothing is
/// chosen and no counter is put (CR 101.3), and the event is published.</item>
/// </list>
/// </summary>
public static class BolsterAction
{
    /// <summary>
    /// <paramref name="player"/> bolsters <paramref name="count"/>
    /// (CR 701.39a). Returns the creature the player chose, "the chosen
    /// creature" of the card that asked; null when they control none.
    /// </summary>
    public static async ValueTask<Permanent?> BolsterAsync(
        Player player,
        int count,
        IPlayerAgent? agent = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (count < 0) count = 0;

        // "a creature you control with the least toughness or tied for least
        // toughness among creatures you control"
        var least = LeastToughnessOf(player);
        var chosen = least.Count switch
        {
            0 => null,
            1 => least[0],
            _ => await ChooseAsync(player, least, agent, ct).ConfigureAwait(false),
        };

        // "Put N +1/+1 counters on that creature."
        if (chosen is not null && count > 0) CountersService.Add(chosen, CounterType.PlusOnePlusOne, count);

        player.Bus?.Publish(new KeywordActionEvent(
            KeywordActionFamilies.Bolster, player, count, chosen is null ? [] : [chosen]));
        return chosen;
    }

    /// <summary>The creatures <paramref name="player"/> controls that have the
    /// least toughness among the creatures they control (CR 701.39a), in
    /// battlefield order; empty when they control none.</summary>
    public static IReadOnlyList<Permanent> LeastToughnessOf(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var creatures = player.Zones.Battlefield.GetCards().Creatures().ToList();
        if (creatures.Count == 0) return [];
        var least = creatures.Min(c => c.GetEffectiveToughness());
        return creatures.Where(c => c.GetEffectiveToughness() == least).ToList();
    }

    private static async ValueTask<Permanent> ChooseAsync(
        Player player, IReadOnlyList<Permanent> tied, IPlayerAgent? agent, CancellationToken ct)
    {
        agent ??= AgentRegistry.Get(player);
        if (agent is null) return tied[0];
        var picked = await agent.ChooseFromBattlefieldAsync(player, tied, BotIntent.Buff, ct).ConfigureAwait(false);
        return picked is Permanent chosen && tied.Contains(chosen) ? chosen : tied[0];
    }
}
