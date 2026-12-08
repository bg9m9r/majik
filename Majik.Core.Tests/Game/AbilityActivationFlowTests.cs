using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Payments;
using Creature = Majik.Core.Cards.Creature;

public class AbilityActivationFlowTests
{
    private readonly TestGame _game = new();
    private IEventBus _bus => _game.Services.EventBus;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public async Task Activate_PushesAbilityOntoStack_FiresEvent()
    {
        var stack = _game.Services.Stack;
        var flow = new AbilityActivationFlow(stack, _bus);
        var pinger = new Creature("Pinger", "2U", 1, 1) { Owner = _alice, Controller = _alice };
        var ability = new ActivatedAbility(pinger, _alice);

        AbilityActivatedEvent? fired = null;
        _bus.Subscribe<AbilityActivatedEvent>(e => fired = e);

        var agent = new ScriptedAgent();
        agent.QueueMana(PaymentAnswer.Proposed);
        _alice.AddManaToPool(ManaCost.Parse("1"));

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, stack);

        await flow.ActivateAsync(_alice, ability,
            targetRequests: System.Array.Empty<TargetRequest>(),
            cost: ManaCost.Parse("1"),
            agent: agent, ctx: ctx);

        stack.Count.Should().Be(1);
        fired.Should().NotBeNull();
        fired!.Ability.Should().BeSameAs(ability);
    }

    [Fact]
    public async Task Activate_UnpayableCost_NeverReachesTheStack()
    {
        // #4492 - CR 602.2b, 732.1: a cost that is not paid reverses the activation.
        var stack = _game.Services.Stack;
        var flow = new AbilityActivationFlow(stack, _bus);
        var pinger = new Creature("Pinger", "2U", 1, 1) { Owner = _alice, Controller = _alice };
        var ability = new ActivatedAbility(pinger, _alice);
        AbilityActivatedEvent? fired = null;
        _bus.Subscribe<AbilityActivatedEvent>(e => fired = e);
        var agent = new ScriptedAgent();
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, stack);

        var activate = () => flow.ActivateAsync(_alice, ability,
            targetRequests: System.Array.Empty<TargetRequest>(),
            cost: ManaCost.Parse("1"),
            agent: agent, ctx: ctx);

        await activate.Should().ThrowAsync<System.InvalidOperationException>();
        stack.Count.Should().Be(0);
        fired.Should().BeNull();
    }

    [Fact]
    public async Task Activate_NoCost_SkipsManaPrompt()
    {
        var stack = _game.Services.Stack;
        var flow = new AbilityActivationFlow(stack, _bus);
        var pinger = new Creature("Pinger", "2U", 1, 1) { Owner = _alice, Controller = _alice };
        var ability = new ActivatedAbility(pinger, _alice);

        var agent = new ScriptedAgent(); // no mana queued
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice,
            1, StepStateType.PreCombatMain, stack);

        await flow.ActivateAsync(_alice, ability,
            targetRequests: System.Array.Empty<TargetRequest>(),
            cost: null,
            agent: agent, ctx: ctx);

        stack.Count.Should().Be(1);
    }
}
