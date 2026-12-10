using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Spells;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// End-to-end tests for Consign to Memory (Modern Horizons 3, {U}).
/// Oracle (Scryfall, MH3):
///   "Replicate {1} (...)
///    Counter target triggered ability or colorless spell."
///
/// Coverage:
///   * Identity (Instant {U}, blue).
///   * Dispatcher entry returns the correct shape.
///   * SpellDefinition shape (1 target triggered-ability-or-colorless-spell
///     request).
///   * Counter a colorless spell → lands in graveyard (CR 701.5a).
///   * Counter a triggered ability on the stack → removed (CR 701.5b).
///   * Coloured spell target → no-op at resolution (CR 608.2b).
///   * Activated ability target → no-op at resolution (CR 608.2b — not in
///     the printed oracle predicate).
/// </summary>
public class ConsignToMemoryTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private readonly SpellCastFlow _flow;
    private Majik.Core.Services.ZoneService _zones => _game.Services.Zones;
    private Majik.Core.Services.StackResolver _resolver => _game.Services.Resolver;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public ConsignToMemoryTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void Create_HasInstantShape_Blue()
    {
        var consign = (Instant)_game.Game.CreateCard(_alice, "Consign to Memory");

        consign.Name.Should().Be("Consign to Memory");
        consign.HasType(CardType.Instant).Should().BeTrue();
        consign.ManaCost.Should().Be("{U}");
        CardColors.GetColors(consign).Should().Contain(ManaColor.Blue);
        consign.ManaCostValue.TotalValue.Should().Be(1);
    }

    [Fact]
    public void NamedCardFactory_DispatchByName_ReturnsConsignShape()
    {
        var dispatched = NamedCardFactory.Create("Consign to Memory", _alice);

        dispatched.Should().BeOfType<Instant>();
        dispatched.Name.Should().Be("Consign to Memory");
        dispatched.ManaCost.Should().Be("{U}");
    }

    [Fact]
    public void SpellDefinition_DeclaresSingleTriggeredOrColorlessTargetRequest()
    {
        var def = ConsignToMemoryFactory.BuildSpellDefinition(o => o, null);

        def.Modes.Should().BeEmpty();
        def.HasVariableX.Should().BeFalse();
        def.TargetRequests.Should().HaveCount(1);
        def.TargetRequests[0].MinTargets.Should().Be(1);
        def.TargetRequests[0].MaxTargets.Should().Be(1);
        def.TargetRequests[0].Description.Should().Contain("triggered ability");
        def.TargetRequests[0].Description.Should().Contain("colorless");
    }

    // -----------------------------------------------------------------------
    // Counter a colorless spell
    // -----------------------------------------------------------------------

    [Fact]
    public async Task CountersColorlessSpell()
    {
        var consign = (Instant)_game.Game.CreateCard(_alice, "Consign to Memory");
        _game.Place(_alice, consign, ZoneType.Hand);

        // Bob casts a colorless spell (a generic-cost Artifact, e.g. Sol
        // Ring stand-in {1}).
        var bobRock = new Instant("Generic Rock", "{1}") { Owner = _bob, Controller = _bob };
        var bobSpell = new Majik.Core.Spells.Spell(bobRock, _bob);
        _stack.Push(bobSpell);

        // Sanity-check: spell is colourless.
        CardColors.GetColors(bobRock).Should().BeEmpty();

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bobSpell });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, consign,
            ConsignToMemoryFactory.BuildSpellDefinition(o => o, _stack),
            agent, ctx,
            alternativeCost: null);

        _resolver.ResolveTop(_stack);

        bobRock.Zone.Should().Be(ZoneType.Graveyard,
            because: "Consign to Memory counters the colorless spell (CR 701.5a)");
    }

    // -----------------------------------------------------------------------
    // Counter a triggered ability on the stack
    // -----------------------------------------------------------------------

    [Fact]
    public async Task CountersTriggeredAbilityOnStack()
    {
        var consign = (Instant)_game.Game.CreateCard(_alice, "Consign to Memory");
        _game.Place(_alice, consign, ZoneType.Hand);

        // Bob has a triggered ability on the stack (e.g. some ETB
        // trigger). Source is a battlefield card he controls.
        var bobSource = new Creature("Bob's Bear", "{1}{G}", 2, 2)
        {
            Owner = _bob,
            Controller = _bob,
        };
        _game.Place(_bob, bobSource);
        var ranEffect = false;
        var trigger = new TriggeredAbility(
            bobSource,
            _bob,
            Triggers.OnEnterBattlefieldSelf(bobSource),
            effects: new IEffect[] { new Effect("eff", () => ranEffect = true) });
        _stack.Push(trigger);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)trigger });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, consign,
            ConsignToMemoryFactory.BuildSpellDefinition(o => o, _stack),
            agent, ctx,
            alternativeCost: null);

        // After Consign resolves, the triggered ability should no longer be
        // on the stack. Consign itself is on top of the stack now; resolve
        // it, then verify the trigger has been removed entirely (and never
        // resolved).
        _resolver.ResolveTop(_stack);

        _stack.GetAll().Should().NotContain(trigger,
            because: "Consign to Memory removes the targeted triggered ability from the stack (CR 701.5b)");
        ranEffect.Should().BeFalse(
            because: "the countered ability's effects never run");
    }

    // -----------------------------------------------------------------------
    // Coloured spell — illegal target
    // -----------------------------------------------------------------------

    [Fact]
    public async Task DoesNotCounterColouredSpell()
    {
        var consign = (Instant)_game.Game.CreateCard(_alice, "Consign to Memory");
        _game.Place(_alice, consign, ZoneType.Hand);

        // Bob casts a coloured spell (Lightning Bolt {R}).
        var bobBolt = new Instant("Lightning Bolt", "{R}") { Owner = _bob, Controller = _bob };
        var bobSpell = new Majik.Core.Spells.Spell(bobBolt, _bob);
        _stack.Push(bobSpell);

        CardColors.GetColors(bobBolt).Should().Contain(ManaColor.Red);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bobSpell });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        // CR 601.2c — a coloured spell is not a legal target for "target triggered ability or colorless spell":
        // the cast is illegal and is reversed (CR 732.1).
        var cast = () => _flow.CastAsync(
            _alice, consign,
            ConsignToMemoryFactory.BuildSpellDefinition(o => o, _stack),
            agent, ctx,
            alternativeCost: null);
        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a legal target*");
        consign.Zone.Should().Be(ZoneType.Hand, "the illegal cast is reversed");

        // The target is untouched.
        bobBolt.Zone.Should().NotBe(ZoneType.Graveyard,
            because: "Consign to Memory does not counter coloured spells");
    }

    // -----------------------------------------------------------------------
    // Activated ability — illegal target (not in printed predicate)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task DoesNotCounterActivatedAbility()
    {
        var consign = (Instant)_game.Game.CreateCard(_alice, "Consign to Memory");
        _game.Place(_alice, consign, ZoneType.Hand);

        // Bob has an activated ability on the stack.
        var bobSource = new Creature("Bob's Pinger", "{1}{U}", 1, 1)
        {
            Owner = _bob,
            Controller = _bob,
        };
        _game.Place(_bob, bobSource);
        var ranEffect = false;
        var ability = new ActivatedAbility(
            bobSource,
            _bob,
            effects: new IEffect[] { new Effect("eff", () => ranEffect = true) });
        _stack.Push(ability);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)ability });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        // CR 601.2c — an activated ability is not a legal target for "target triggered ability or colorless spell":
        // the cast is illegal and is reversed (CR 732.1).
        var cast = () => _flow.CastAsync(
            _alice, consign,
            ConsignToMemoryFactory.BuildSpellDefinition(o => o, _stack),
            agent, ctx,
            alternativeCost: null);
        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a legal target*");
        consign.Zone.Should().Be(ZoneType.Hand, "the illegal cast is reversed");

        // The target is untouched.
        _stack.GetAll().Should().Contain(ability,
            because: "Consign to Memory does not counter activated abilities — only triggered abilities");
        ranEffect.Should().BeFalse(
            because: "the activated ability hasn't resolved yet (still on stack)");
    }
}
