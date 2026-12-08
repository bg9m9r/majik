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
/// End-to-end tests for Essence Scatter ({1}{U}).
/// Oracle: "Counter target creature spell."
///
/// Mirror of <see cref="NegateTests"/> with the inverse type filter:
/// counters only creature spells; a noncreature spell is an illegal target
/// at resolution (CR 608.2b) and the effect does nothing.
/// </summary>
public class EssenceScatterTests
{
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private readonly SpellCastFlow _flow;
    private ZoneService _zones => _game.Services.Zones;
    private StackResolver _resolver => _game.Services.Resolver;
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public EssenceScatterTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    [Fact]
    public void Create_HasInstantShape_Blue()
    {
        var card = (Instant)_game.Game.CreateCard(_alice, "Essence Scatter");

        card.Name.Should().Be("Essence Scatter");
        card.HasType(CardType.Instant).Should().BeTrue();
        CardColors.GetColors(card).Should().Contain(ManaColor.Blue);
        card.ManaCostValue.TotalValue.Should().Be(2);
    }

    [Fact]
    public void NamedCardFactory_DispatchByName_ReturnsShape()
    {
        var dispatched = NamedCardFactory.Create("Essence Scatter", _alice);

        dispatched.Should().BeOfType<Instant>();
        dispatched.Name.Should().Be("Essence Scatter");
        dispatched.ManaCost.Should().Be("{1}{U}");
    }

    [Fact]
    public void SpellDefinition_DeclaresSingleTargetCreatureSpellRequest()
    {
        var def = EssenceScatterFactory.BuildSpellDefinition(o => o, null);

        def.Modes.Should().BeEmpty();
        def.HasVariableX.Should().BeFalse();
        def.TargetRequests.Should().HaveCount(1);
        def.TargetRequests[0].MinTargets.Should().Be(1);
        def.TargetRequests[0].MaxTargets.Should().Be(1);
        def.TargetRequests[0].Description.Should().Contain("creature");
    }

    [Fact]
    public async Task CountersCreatureSpell()
    {
        var card = (Instant)_game.Game.CreateCard(_alice, "Essence Scatter");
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
            EssenceScatterFactory.BuildSpellDefinition(o => o, _stack),
            agent, ctx, alternativeCost: null);

        _resolver.ResolveTop(_stack);

        bobBear.Zone.Should().Be(ZoneType.Graveyard,
            because: "Essence Scatter counters the creature spell");
    }

    [Fact]
    public async Task DoesNotCounterNoncreatureSpell()
    {
        var card = (Instant)_game.Game.CreateCard(_alice, "Essence Scatter");
        _game.Place(_alice, card, ZoneType.Hand);

        var bobBolt = new Instant("Lightning Bolt", "{R}") { Owner = _bob, Controller = _bob };
        var bobSpell = new Majik.Core.Spells.Spell(bobBolt, _bob);
        _stack.Push(bobSpell);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bobSpell });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        // CR 601.2c: the target is already illegal when the spell is cast, so
        // the cast is reversed and nothing happens to the target (#3667).
        var cast = () => _flow.CastAsync(
            _alice, card,
            EssenceScatterFactory.BuildSpellDefinition(o => o, _stack),
            agent, ctx, alternativeCost: null);
        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a legal target*");

        bobBolt.Zone.Should().NotBe(ZoneType.Graveyard,
            because: "Essence Scatter does not counter noncreature spells");
    }
}
