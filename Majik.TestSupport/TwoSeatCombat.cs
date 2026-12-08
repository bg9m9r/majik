using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;

namespace Majik.TestSupport;

/// <summary>
/// <see cref="CombatFlow"/> for a test of two players, naming the two seats'
/// agents. The engine takes every seat's agent and asks the ones the combat
/// names (CR 802.4).
/// </summary>
public static class TwoSeatCombat
{
    public static Task RunCombatAsync(
        this CombatFlow flow,
        Player attacker,
        Player defender,
        IPlayerAgent attackerAgent,
        IPlayerAgent defenderAgent,
        IReadOnlyList<Permanent> attackers,
        GameContext ctx,
        CancellationToken ct = default,
        Func<StepStateType, CancellationToken, Task>? grantStepPriority = null,
        Action<StepStateType>? enterStep = null) =>
        flow.RunCombatAsync(attacker, Seats(attacker, attackerAgent, defender, defenderAgent),
            attackers, ctx, ct, grantStepPriority, enterStep);

    private static Dictionary<Player, IPlayerAgent> Seats(
        Player attacker, IPlayerAgent attackerAgent, Player defender, IPlayerAgent defenderAgent) =>
        new() { [attacker] = attackerAgent, [defender] = defenderAgent };
}
