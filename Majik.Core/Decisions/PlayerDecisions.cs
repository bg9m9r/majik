using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Decisions;

/// <summary>
/// Where code that has a player but no channel in hand finds one: the player's
/// game (<see cref="Player.Game"/>), never a static. Only a player of no game
/// (code run by hand, with agents set in <see cref="AgentRegistry"/>) is still
/// looked up there, here and nowhere else in the engine (#4611,
/// <c>AgentRegistryReadGuardTests</c>). The by-hand path goes with
/// <c>AgentRegistry</c> (step 8.6).
/// </summary>
internal static class PlayerDecisions
{
    private static readonly IDecisions ByHand = new AgentDecisions(AgentRegistry.Get);

    /// <summary>
    /// How to ask <paramref name="player"/> a question. In a game it is the
    /// game's channel, which also says who answers while another player
    /// controls them (CR 720.1).
    /// </summary>
    public static IDecisions Of(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return player.Game?.Services.Decisions ?? ByHand;
    }

    /// <summary><see cref="Of(Player)"/>, unless the caller was handed the
    /// agent that answers.</summary>
    public static IDecisions Of(Player player, IPlayerAgent? agent) =>
        agent is null ? Of(player) : AgentDecisions.Of(agent);

    /// <summary>
    /// The agent that makes <paramref name="player"/>'s choices (the
    /// controller's while they are controlled, CR 720.1), asking through their
    /// game's channel. Null when none is registered. Only
    /// <see cref="Majik.Core.Abilities.ResolutionContext"/> still takes the agent
    /// itself, until step 8.6; everything else asks <see cref="Of(Player)"/>.
    /// </summary>
    public static IPlayerAgent? AgentOf(Player player)
    {
        if (player is null) return null;
        return player.Game is { } game ? game.Services.Decisions.AgentOf(player) : AgentRegistry.Get(player);
    }
}
