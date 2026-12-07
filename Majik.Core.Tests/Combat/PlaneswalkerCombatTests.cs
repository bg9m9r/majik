using FluentAssertions;
using Majik.Core.Combat;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;
using Planeswalker = Majik.Core.Cards.Planeswalker;
using Majik.TestSupport;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// CR 508.1a — attackers choose between defending player and a planeswalker
/// they control. Damage to a planeswalker removes loyalty counters (CR 120.3c).
/// </summary>
public class PlaneswalkerCombatTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private ZoneService _zones => _game.Services.Zones;
    private StateBasedActions _sba => _game.Services.StateBasedActions;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public async Task AttackPlaneswalker_UnblockedAttacker_RemovesLoyalty()
    {
        var pw = new Planeswalker("Jace", "2UU", startingLoyalty: 4) { Owner = _bob, Controller = _bob };
        _game.Place(_bob, pw);

        var bear = NewCreature("Bear", 2, 2, _alice);
        bear.HasSummoningSickness = false;
        _game.Place(_alice, bear);

        var flow = _game.Services.Combat;
        var atk = new ScriptedAgent();
        atk.QueueAttackers(new CombatPlan(new[]
        {
            new Majik.Core.Players.Agents.AttackerDeclaration(bear, pw),
        }));
        var blk = new ScriptedAgent();
        blk.QueueBlockers(BlockPlan.None);

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.DeclareAttackers, _game.Services.Stack);

        await flow.RunCombatAsync(_alice, _bob, atk, blk,
            new[] { bear }, ctx);

        pw.Loyalty.Should().Be(2); // 4 - 2 from bear
        _bob.LifeTotal.Should().Be(20); // life unchanged
    }

    [Fact]
    public async Task AttackPlaneswalker_LethalDamage_PutsItInGraveyard()
    {
        var pw = new Planeswalker("Jace", "2UU", startingLoyalty: 3) { Owner = _bob, Controller = _bob };
        _game.Place(_bob, pw);
        _game.Place(_bob, pw);

        var giant = NewCreature("Giant", 5, 5, _alice);
        giant.HasSummoningSickness = false;
        _game.Place(_alice, giant);

        var flow = _game.Services.Combat;
        var atk = new ScriptedAgent();
        atk.QueueAttackers(new CombatPlan(new[]
        {
            new Majik.Core.Players.Agents.AttackerDeclaration(giant, pw),
        }));
        var blk = new ScriptedAgent();
        blk.QueueBlockers(BlockPlan.None);

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.DeclareAttackers, _game.Services.Stack);

        await flow.RunCombatAsync(_alice, _bob, atk, blk,
            new[] { giant }, ctx);

        pw.Counters.Count(Majik.Core.Counters.CounterType.Loyalty).Should().Be(0);
        pw.Zone.Should().Be(ZoneType.Graveyard);
    }

    private static Creature NewCreature(string name, int p, int t, Player owner) =>
        new(name, "1", p, t) { Owner = owner, Controller = owner };
}
