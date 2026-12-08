using FluentAssertions;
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
/// End-to-end tests for Flashfreeze ({1}{U}).
/// Oracle: "Counter target red or green spell."
///
/// Mirror of <see cref="EssenceScatterTests"/> / Negate with a colour filter
/// instead of a type filter: counters only red or green spells (CR 105.1); a
/// blue spell is an illegal target at resolution (CR 608.2b) and the effect
/// does nothing.
/// </summary>
[Trait("Color", "U")]
public class FlashfreezeTests
{
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private readonly SpellCastFlow _flow;
    private ZoneService _zones => _game.Services.Zones;
    private StackResolver _resolver => _game.Services.Resolver;
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public FlashfreezeTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    [Fact]
    public void Create_HasInstantShape_Blue_TwoMana()
    {
        var card = (Instant)_game.Game.CreateCard(_alice, "Flashfreeze");

        card.Name.Should().Be("Flashfreeze");
        card.HasType(CardType.Instant).Should().BeTrue();
        CardColors.GetColors(card).Should().Contain(ManaColor.Blue);
        card.ManaCostValue.TotalValue.Should().Be(2);
    }

    [Fact]
    public void SpellDefinition_DeclaresSingleTargetRedOrGreenSpellRequest()
    {
        var def = FlashfreezeFactory.BuildSpellDefinition(o => o, null);

        def.Modes.Should().BeEmpty();
        def.HasVariableX.Should().BeFalse();
        def.TargetRequests.Should().HaveCount(1);
        def.TargetRequests[0].MinTargets.Should().Be(1);
        def.TargetRequests[0].MaxTargets.Should().Be(1);
        def.TargetRequests[0].Description.Should().Contain("red or green");
    }

    [Fact]
    public async Task CountersRedSpell()
    {
        var card = (Instant)_game.Game.CreateCard(_alice, "Flashfreeze");
        _game.Place(_alice, card, ZoneType.Hand);

        var bobBolt = new Instant("Lightning Bolt", "{R}") { Owner = _bob, Controller = _bob };
        var bobSpell = new Majik.Core.Spells.Spell(bobBolt, _bob);
        _stack.Push(bobSpell);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bobSpell });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, card,
            FlashfreezeFactory.BuildSpellDefinition(o => o, _stack),
            agent, ctx, alternativeCost: null);

        _resolver.ResolveTop(_stack);

        bobBolt.Zone.Should().Be(ZoneType.Graveyard,
            because: "Flashfreeze counters the red spell");
    }

    [Fact]
    public async Task CountersGreenSpell()
    {
        var card = (Instant)_game.Game.CreateCard(_alice, "Flashfreeze");
        _game.Place(_alice, card, ZoneType.Hand);

        var bobBear = new Creature("Grizzly Bears", "{1}{G}", 2, 2) { Owner = _bob, Controller = _bob };
        var bobSpell = new Majik.Core.Spells.Spell(bobBear, _bob);
        _stack.Push(bobSpell);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bobSpell });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, card,
            FlashfreezeFactory.BuildSpellDefinition(o => o, _stack),
            agent, ctx, alternativeCost: null);

        _resolver.ResolveTop(_stack);

        bobBear.Zone.Should().Be(ZoneType.Graveyard,
            because: "Flashfreeze counters the green spell");
    }

    [Fact]
    public async Task DoesNotCounterBlueSpell()
    {
        var card = (Instant)_game.Game.CreateCard(_alice, "Flashfreeze");
        _game.Place(_alice, card, ZoneType.Hand);

        var bobCounter = new Instant("Cancel", "{1}{U}{U}") { Owner = _bob, Controller = _bob };
        var bobSpell = new Majik.Core.Spells.Spell(bobCounter, _bob);
        _stack.Push(bobSpell);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bobSpell });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        // CR 601.2c / 115.1 — a blue spell is not a legal target for "target
        // red or green spell": the cast is illegal and reversed (CR 732.1).
        var cast = () => _flow.CastAsync(
            _alice, card,
            FlashfreezeFactory.BuildSpellDefinition(o => o, _stack),
            agent, ctx, alternativeCost: null);

        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Cancel is not a legal target*");
        bobCounter.Zone.Should().NotBe(ZoneType.Graveyard,
            because: "Flashfreeze does not counter blue (non-red, non-green) spells");
        card.Zone.Should().Be(ZoneType.Hand, "the illegal cast is reversed");
    }
}
