using FluentAssertions;
using Majik.Core.Combat;
using Majik.Core.Events;
using Majik.Core.Formats.Commander;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;
using Majik.TestSupport;

public class CommanderDamageInCombatTests
{
    private readonly TestGame _game = new(alice: new(Life: 40), bob: new(Life: 40));
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private ZoneService _zones => _game.Services.Zones;
    private StateBasedActions _sba => _game.Services.StateBasedActions;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public async Task CommanderUnblocked_RecordsDamage_OnDefenderState()
    {
        var cmdr = new Creature("Krenko", "3R", 5, 5)
        {
            Owner = _alice, Controller = _alice, 
            HasSummoningSickness = false,
            IsCommander = true,
        };
        _game.Place(_alice, cmdr);
        _bob.Commander = new CommanderState(_bob, cmdr); // dummy own commander not relevant

        var flow = _game.Services.Combat;
        var atk = new ScriptedAgent();
        atk.QueueAttackers(new CombatPlan(new[]
        { new Majik.Core.Players.Agents.AttackerDeclaration(cmdr, _bob) }));
        var blk = new ScriptedAgent();
        blk.QueueBlockers(BlockPlan.None);

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.DeclareAttackers, _game.Services.Stack);

        await flow.RunCombatAsync(_alice, _bob, atk, blk,
            new[] { cmdr }, ctx);

        _bob.Commander.CommanderDamageTaken[cmdr].Should().Be(5);
        _bob.LifeTotal.Should().Be(35);
    }

    [Fact]
    public async Task CommanderDealing21Total_PlayerLoses()
    {
        var cmdr = new Creature("Krenko", "3R", 21, 21)
        {
            Owner = _alice, Controller = _alice, 
            HasSummoningSickness = false,
            IsCommander = true,
        };
        _game.Place(_alice, cmdr);
        _bob.Commander = new CommanderState(_bob, cmdr);

        var flow = _game.Services.Combat;
        var atk = new ScriptedAgent();
        atk.QueueAttackers(new CombatPlan(new[]
        { new Majik.Core.Players.Agents.AttackerDeclaration(cmdr, _bob) }));
        var blk = new ScriptedAgent();
        blk.QueueBlockers(BlockPlan.None);

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.DeclareAttackers, _game.Services.Stack);

        await flow.RunCombatAsync(_alice, _bob, atk, blk,
            new[] { cmdr }, ctx);

        _bob.HasLost.Should().BeTrue();
    }
}
