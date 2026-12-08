using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Payments;

public class PriorityLoopCastDispatchTests
{
    private readonly TestGame _game = new();

    [Fact]
    public async Task CastSpellAction_RoutedToDispatcher()
    {
        var stack = _game.Services.Stack;
        var zones = _game.Services.Zones;
        var resolver = _game.Services.Resolver;
        var alice = _game.Alice;
        var bob = _game.Bob;
        var priority = _game.Services.Priority;

        var bolt = _game.Place(alice, new Instant("Bolt", "R"), ZoneType.Hand);

        var dispatcherCalled = false;
        var castFlow = new SpellCastFlow(stack, zones, _game.Services.EventBus);
        Func<Player, PriorityAction.CastSpell, GameContext, Task<bool>> dispatcher = async (player, cast, ctx) =>
        {
            dispatcherCalled = true;
            var sub = new ScriptedAgent();
            sub.QueueMana(PaymentAnswer.Proposed);
            await castFlow.CastAsync(player, cast.Card,
                SpellDefinition.Vanilla(_ => System.Array.Empty<IEffect>()),
                sub, ctx);
            return true; // committed
        };

        var aliceAgent = new ScriptedAgent();
        aliceAgent.QueuePriority(new PriorityAction.CastSpell(bolt, System.Array.Empty<object>()));
        for (var i = 0; i < 5; i++) aliceAgent.QueuePriority(PriorityAction.Pass);
        var bobAgent = new ScriptedAgent();
        for (var i = 0; i < 5; i++) bobAgent.QueuePriority(PriorityAction.Pass);

        var loop = new PriorityLoop(
            new[] { alice, bob }, priority, stack, resolver, zones,
            new Dictionary<Player, IPlayerAgent>
            { [alice] = aliceAgent, [bob] = bobAgent },
            () => 1, () => StepStateType.PreCombatMain,
            _game.Services.LandDrops,
            castDispatcher: dispatcher);

        await loop.RunUntilRoundEndsAsync(alice);

        dispatcherCalled.Should().BeTrue();
        bolt.Zone.Should().Be(ZoneType.Graveyard); // pushed to stack + resolved
    }

    [Fact]
    public async Task CastSpellAction_NoDispatcher_Throws()
    {
        var stack = _game.Services.Stack;
        var zones = _game.Services.Zones;
        var resolver = _game.Services.Resolver;
        var alice = _game.Alice;
        var bob = _game.Bob;
        var priority = _game.Services.Priority;

        var bolt = new Instant("Bolt", "R") { Owner = alice };
        var aliceAgent = new ScriptedAgent();
        aliceAgent.QueuePriority(new PriorityAction.CastSpell(bolt, System.Array.Empty<object>()));

        var loop = new PriorityLoop(
            new[] { alice, bob }, priority, stack, resolver, zones,
            new Dictionary<Player, IPlayerAgent>
            { [alice] = aliceAgent, [bob] = new ScriptedAgent() },
            () => 1, () => StepStateType.PreCombatMain,
            _game.Services.LandDrops);

        var act = async () => await loop.RunUntilRoundEndsAsync(alice);

        await act.Should().ThrowAsync<System.InvalidOperationException>()
            .WithMessage("*castDispatcher*");
    }
}
