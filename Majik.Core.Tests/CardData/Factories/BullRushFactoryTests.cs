using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for Bull Rush (Portal, {R}, Instant — +2/+0 EOT).
///
/// Coverage:
/// - Card identity (Instant, red, {R}, owner/controller wired).
/// - NamedCardFactory dispatcher returns the correct shape.
/// - SpellDefinition shape (1 target creature, no modes, no X).
/// - Cast + resolve: target gets +2/+0.
/// - +2/+0 expires at end of turn (CR 514.2).
/// - Fizzle: target not on battlefield → no-op (CR 608.2b).
/// </summary>
[Trait("Color", "R")]
public class BullRushFactoryTests
{
    private readonly TestGame _game = new();
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private ZoneService _zones => _game.Services.Zones;
    private StackResolver _resolver => _game.Services.Resolver;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private readonly SpellCastFlow _flow;

    public BullRushFactoryTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    [Fact]
    public void Create_HasInstantShape_Red_AtCostR()
    {
        var br = (Instant)_game.Game.CreateCard(_alice, "Bull Rush");

        br.Name.Should().Be("Bull Rush");
        br.ManaCost.Should().Be("{R}");
        br.HasType(CardType.Instant).Should().BeTrue();
        br.Owner.Should().BeSameAs(_alice);
        br.Controller.Should().BeSameAs(_alice);
        CardColors.GetColors(br).Should().Contain(ManaColor.Red);
    }
    [Fact]
    public void SpellDefinition_DeclaresSingleTargetCreatureRequest()
    {
        var def = BullRushFactory.BuildDefinition();

        def.Modes.Should().BeEmpty();
        def.HasVariableX.Should().BeFalse();
        def.TargetRequests.Should().HaveCount(1);
        def.TargetRequests[0].Description.Should().Contain("creature");
        def.TargetRequests[0].MinTargets.Should().Be(1);
        def.TargetRequests[0].MaxTargets.Should().Be(1);
    }

    [Fact]
    public async Task CastAndResolve_TargetGetsPlusTwoPlusZero()
    {
        var bear = BuildBear(_alice);

        var br = (Instant)_game.Game.CreateCard(_alice, "Bull Rush");
        _game.Place(_alice, br, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { bear });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(_alice, br, BullRushFactory.BuildDefinition(), agent, ctx);
        _resolver.ResolveTop(_stack);

        // 2/2 bear + 2 power + 0 toughness = 4/2
        bear.GetPower().Should().Be(4);
        bear.GetToughness().Should().Be(2);
    }

    [Fact]
    public async Task PumpEffect_ExpiresAtEndOfTurn()
    {
        var bear = BuildBear(_alice);
        var svc = bear.ActiveEffects!;

        var br = (Instant)_game.Game.CreateCard(_alice, "Bull Rush");
        _game.Place(_alice, br, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { bear });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(_alice, br, BullRushFactory.BuildDefinition(), agent, ctx);
        _resolver.ResolveTop(_stack);

        bear.GetPower().Should().Be(4);
        bear.GetToughness().Should().Be(2);

        // CR 514.2 — until end of turn effects expire in the cleanup step.
        svc.ExpireEndOfTurn();

        bear.GetPower().Should().Be(2);
        bear.GetToughness().Should().Be(2);
    }

    [Fact]
    public async Task TargetNotOnBattlefield_IsNoOp()
    {
        // Bob's creature is in the graveyard at resolution (CR 608.2b).
        var dead = new Creature("Goblin Piker", "{1}{R}", 2, 1) { Owner = _bob, Controller = _bob };
        _game.Place(_bob, dead, ZoneType.Graveyard);
        dead.ActiveEffects = _game.Services.Effects; // #4750: Place does not wire it off the battlefield

        var br = (Instant)_game.Game.CreateCard(_alice, "Bull Rush");
        _game.Place(_alice, br, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new object[] { dead });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        // CR 601.2c: the target is already illegal when the spell is cast, so
        // the cast is reversed and nothing happens to the target (#3667).
        var cast = () => _flow.CastAsync(_alice, br, BullRushFactory.BuildDefinition(), agent, ctx);
        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a legal target*");

        dead.GetPower().Should().Be(2);
        dead.GetToughness().Should().Be(1);
    }

    private Creature BuildBear(Player owner)
    {
        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2) { Owner = owner, Controller = owner };
        _game.Place(owner, bear);
        return bear;
    }
}
