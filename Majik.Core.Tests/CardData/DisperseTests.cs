using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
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

namespace Majik.Core.Tests.CardData;

/// <summary>
/// End-to-end tests for Disperse ({1}{U}).
/// Oracle: "Return target nonland permanent to its owner's hand."
///
/// Targets any permanent that is NOT a land — creatures, artifacts,
/// enchantments, and planeswalkers are valid targets; lands are not.
/// CR 608.2b: if the chosen target is no longer a permanent on the
/// battlefield at resolution, the effect does nothing.
/// </summary>
public class DisperseTests
{
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private readonly SpellCastFlow _flow;
    private ZoneService _zones => _game.Services.Zones;
    private StackResolver _resolver => _game.Services.Resolver;
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public DisperseTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    // ── Identity ──────────────────────────────────────────────────────────

    [Fact]
    public void Create_HasInstantShape_Blue_TwoMana()
    {
        var card = (Instant)_game.Game.CreateCard(_alice, "Disperse");

        card.Name.Should().Be("Disperse");
        card.HasType(CardType.Instant).Should().BeTrue();
        CardColors.GetColors(card).Should().Contain(ManaColor.Blue);
        card.ManaCost.Should().Be("{1}{U}");
        card.ManaCostValue.TotalValue.Should().Be(2);
    }

    [Fact]
    public void NamedCardFactory_DispatchByName_ReturnsShape()
    {
        var dispatched = NamedCardFactory.Create("Disperse", _alice);

        dispatched.Should().BeOfType<Instant>();
        dispatched.Name.Should().Be("Disperse");
        dispatched.ManaCost.Should().Be("{1}{U}");
    }

    // ── Resolve: creature ─────────────────────────────────────────────────

    [Fact]
    public async Task ReturnsTargetCreatureToOwnersHand()
    {
        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2) { Owner = _bob, Controller = _bob };
        _game.Place(_bob, bear);

        var card = (Instant)_game.Game.CreateCard(_alice, "Disperse");
        _game.Place(_alice, card, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bear });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, card, DisperseFactory.BuildDefinition(), agent, ctx, alternativeCost: null);

        _resolver.ResolveTop(_stack);

        bear.Zone.Should().Be(ZoneType.Hand);
        _bob.Zones.Hand.GetCards().Should().Contain(bear);
        _bob.Zones.Battlefield.GetCards().Should().NotContain(bear);
    }

    // ── Resolve: noncreature permanent (enchantment) ──────────────────────

    [Fact]
    public async Task ReturnsTargetEnchantmentToOwnersHand()
    {
        var enchantment = new Enchantment("Blood Moon", "{2}{R}") { Owner = _bob, Controller = _bob };
        _game.Place(_bob, enchantment);

        var card = (Instant)_game.Game.CreateCard(_alice, "Disperse");
        _game.Place(_alice, card, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)enchantment });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, card, DisperseFactory.BuildDefinition(), agent, ctx, alternativeCost: null);

        _resolver.ResolveTop(_stack);

        enchantment.Zone.Should().Be(ZoneType.Hand);
        _bob.Zones.Hand.GetCards().Should().Contain(enchantment);
        _bob.Zones.Battlefield.GetCards().Should().NotContain(enchantment);
    }

    // ── No-op: land target — lands are not valid targets ─────────────────

    [Fact]
    public async Task NoOp_WhenTargetIsALand()
    {
        // Disperse restricts to "nonland permanent" — a Land passed as raw
        // target resolves to no-op because the land check fires (CR 608.2b
        // plus the nonland restriction in the effect gate).
        var land = new Land("Island") { Owner = _bob, Controller = _bob };
        _game.Place(_bob, land);

        var card = (Instant)_game.Game.CreateCard(_alice, "Disperse");
        _game.Place(_alice, card, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)land });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        // CR 601.2c: the target is already illegal when the spell is cast, so
        // the cast is reversed and nothing happens to the target (#3667).
        var cast = () => _flow.CastAsync(
            _alice, card, DisperseFactory.BuildDefinition(), agent, ctx, alternativeCost: null);
        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a legal target*");

        // Land must stay on battlefield — Disperse cannot target lands.
        land.Zone.Should().Be(ZoneType.Battlefield, because: "Disperse only targets nonland permanents");
        _bob.Zones.Battlefield.GetCards().Should().Contain(land);
        _bob.Zones.Hand.GetCards().Should().NotContain(land);
    }

    // ── No-op: target not on battlefield at resolution ────────────────────

    [Fact]
    public async Task NoOp_WhenTargetNotOnBattlefieldAtResolution()
    {
        // Target starts in graveyard — simulates a permanent that died before
        // Disperse resolved (CR 608.2b: illegal / no longer on battlefield → no-op).
        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2) { Owner = _bob, Controller = _bob };
        _game.Place(_bob, bear, ZoneType.Graveyard);

        var card = (Instant)_game.Game.CreateCard(_alice, "Disperse");
        _game.Place(_alice, card, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bear });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        // CR 601.2c: the target is already illegal when the spell is cast, so
        // the cast is reversed and nothing happens to the target (#3667).
        var cast = () => _flow.CastAsync(
            _alice, card, DisperseFactory.BuildDefinition(), agent, ctx, alternativeCost: null);
        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a legal target*");

        bear.Zone.Should().Be(ZoneType.Graveyard, because: "the cast was reversed: nothing happens to an illegal target (CR 601.2c)");
        _bob.Zones.Hand.GetCards().Should().NotContain(bear);
    }
}
