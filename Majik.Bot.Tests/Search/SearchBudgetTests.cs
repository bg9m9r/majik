using FluentAssertions;
using Majik.Bot.Search;
using Majik.Core.StateMachine;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// #5047 — the search bot decides by work, not by the clock: a config that asks
/// for no latency cap runs its whole iteration budget however slow the machine
/// is, so a loaded runner picks the same move as an idle one.
/// </summary>
public class SearchBudgetTests
{
    /// <summary>
    /// Two root moves, the worse one listed first. The first playout takes longer
    /// than the 1500 ms the search used to be cut off at by default, as a cold
    /// playout on a loaded runner can.
    /// </summary>
    private sealed class SlowFirstPlayout : ISearchSimulator
    {
        private bool _slept;

        public SimDecision Advance(SimState root, IReadOnlyList<SimMove> pathFromRoot) =>
            pathFromRoot.Count == 0
                ? new SimDecision(SimDecisionKind.DeclareAttackers,
                    new[] { SimMove.ForTest("worse"), SimMove.ForTest("better") })
                : new SimDecision(SimDecisionKind.Priority, Array.Empty<SimMove>());

        public double Rollout(
            SimState root, IReadOnlyList<SimMove> pathFromRoot, int depthTurns,
            RolloutDepth rolloutDepth = RolloutDepth.FullTurnPlus)
        {
            if (!_slept)
            {
                _slept = true;
                Thread.Sleep(1600);
            }

            return pathFromRoot[0].Key == "better" ? 10.0 : 0.0;
        }
    }

    [Fact]
    public void ByDefault_ASlowPlayout_DoesNotCutTheSearchShort()
    {
        var game = new TestGame();
        var root = SimState.Capture(
            new[] { game.Alice, game.Bob }, game.Alice, 1, PhaseStateType.Combat, searchedSeat: game.Alice);

        var config = SearchStrategy.ConfigFrom(new BotConfig("Burn", Strategy: "mcts"))
            with { MaxIterations = 6 };

        var result = new Mcts(new SlowFirstPlayout(), config).SearchWithStats(root);

        result.RootStats.Sum(s => s.Visits).Should().Be(6, "the iteration budget alone bounds a default search");
        result.Best.Key.Should().Be("better", "both moves were looked at");
    }
}
