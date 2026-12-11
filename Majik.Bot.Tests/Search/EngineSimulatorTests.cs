using FluentAssertions;
using Majik.Bot.Evaluation;
using Majik.Bot.Search;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Bot.Tests.Search;

public class EngineSimulatorTests
{
    [Fact]
    public async Task SiegeKeepsItsDefenseAndProtectorInTheCombatSimulation()
    {
        using var game = new TestGame(alice: new(Deck: ["Forest"]), bob: new(Deck: ["Forest"]));
        var siege = (Battle)await game.EnterAsync(game.Alice, "Invasion of Gobakhan // Lightshield Array");
        Majik.Core.Services.CountersService.Remove(siege, Majik.Core.Counters.CounterType.Defense);
        game.Place(game.Alice, "Grizzly Bears");
        var clone = Majik.Core.Simulation.GameStateCloner.Clone(game.Players);
        var clonedSiege = (Battle)clone.CardMap[siege.InstanceId];
        clonedSiege.Counters.Count(Majik.Core.Counters.CounterType.Defense).Should().Be(2);
        clonedSiege.BattleProtectorId.Should().Be(clone.PlayerMap[game.Bob].Id);

        var root = SimState.Capture(game.Players, game.Alice, turnNumber: 3, phase: PhaseStateType.Combat, searchedSeat: game.Alice);
        var sim = new EngineSimulator(ArchetypeWeights.ForArchetype("Burn"));
        var decision = sim.Advance(root, []);
        decision.Kind.Should().Be(SimDecisionKind.DeclareAttackers);
        var result = sim.Rollout(root, [decision.LegalMoves.First(m => m.IsAllOutAttack)], depthTurns: 0);
        double.IsFinite(result).Should().BeTrue();
        siege.Counters.Count(Majik.Core.Counters.CounterType.Defense).Should().Be(2);
    }

    // CR 310.11a. A bot answers the protector question itself in a four-seat game, and the
    // simulation's copy keeps that seat and not merely the first opponent.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InFourSeats_ABotChoosesAProtector_AndACopyKeepsIt(bool search)
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.SetAgent(game.Alice, search ? new SearchAgent(game.Alice) : new BotPlayerAgent(game.Alice, new BotConfig("Burn")));

        var siege = (Battle)await game.EnterAsync(game.Alice, "Invasion of Gobakhan // Lightshield Array");

        var protector = game.Players.Single(p => p.Id == siege.BattleProtectorId);
        protector.Should().NotBeSameAs(game.Alice);

        siege.ChangeController(game.Bob);
        game.Script(game.Bob).QueueChoice(_ => [game.Carol]);
        game.CheckStateBasedActions();
        var clone = Majik.Core.Simulation.GameStateCloner.Clone(game.Players);
        var cloned = (Battle)clone.CardMap[siege.InstanceId];
        cloned.BattleProtectorId.Should().Be(siege.BattleProtectorId);
        cloned.Counters.Count(Majik.Core.Counters.CounterType.Defense).Should().Be(3);
    }

    [Fact]
    public void Simulator_Advance_GivesAttackDecision_AndRollout_RewardsLethalSwing()
    {
        // Alice: enough power on board to kill Bob if unblocked; Bob: no blockers, low life.
        var game = new TestGame(bob: new(Life: 3));
        var alice = game.Alice; var bob = game.Bob;
        foreach (var n in new[]{"A","B"}) { var c = new Creature($"Bear{n}", "{1}{G}", 2,2); c.ChangeOwner(alice); game.Place(alice, c, ZoneType.Battlefield); c.ClearSummoningSickness(); }
        foreach (var _ in Enumerable.Range(0,15)) { var f=new Land("Forest"); f.ChangeOwner(alice); game.Place(alice, f, ZoneType.Library); var g=new Land("Forest"); g.ChangeOwner(bob); game.Place(bob, g, ZoneType.Library); }

        var root = SimState.Capture(new[]{alice,bob}, activePlayer: alice, turnNumber: 3, phase: PhaseStateType.Combat, searchedSeat: alice);
        var sim = new EngineSimulator(ArchetypeWeights.ForArchetype("Burn"));

        var decision = sim.Advance(root, System.Array.Empty<SimMove>());
        decision.IsTerminal.Should().BeFalse();
        decision.Kind.Should().Be(SimDecisionKind.DeclareAttackers);

        var allOut = decision.LegalMoves.First(m => m.IsAllOutAttack);
        // depthTurns: 0 = only the current partial turn (turn 3, starting at
        // DeclareAttackers) is played out; no additional full turns are run.
        // Swing: 2x 2/2 hits Bob (3 life) => 4 damage => Bob dies this turn => WinValue.
        // Pass: no attack this turn => turn ends, both players alive => BoardEval score (< WinValue).
        var swingValue = sim.Rollout(root, new[]{ allOut }, depthTurns: 0);
        var passValue  = sim.Rollout(root, new[]{ decision.LegalMoves.First(m => m.IsEmptyAttack) }, depthTurns: 0);
        swingValue.Should().BeGreaterThan(passValue);   // swinging (4 dmg vs 3 life => win) beats doing nothing
    }
}
