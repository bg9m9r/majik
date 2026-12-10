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
/// End-to-end tests for An Offer You Can't Refuse (Streets of New Capenna, {U}).
/// Oracle: "Counter target noncreature spell. Its controller creates two
/// Treasure tokens. (They're artifacts with "{T}, Sacrifice this token: Add
/// one mana of any color.")"
///
/// Coverage:
///   * Card identity ({U} Instant, blue, dispatch by name).
///   * SpellDefinition shape (1 target noncreature spell request).
///   * Counter a noncreature spell → lands in graveyard (CR 701.5) AND its
///     controller gets two Treasure tokens (CR 111.10).
///   * Target is a creature spell → no-op at resolution: not countered, no
///     Treasures minted (CR 608.2b).
/// </summary>
public class AnOfferYouCantRefuseTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private readonly SpellCastFlow _flow;
    private Majik.Core.Services.ZoneService _zones => _game.Services.Zones;
    private Majik.Core.Services.StackResolver _resolver => _game.Services.Resolver;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public AnOfferYouCantRefuseTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void Create_HasInstantShape_Blue()
    {
        var offer = (Instant)_game.Game.CreateCard(_alice, "An Offer You Can't Refuse");

        offer.Name.Should().Be("An Offer You Can't Refuse");
        offer.HasType(CardType.Instant).Should().BeTrue();
        offer.ManaCost.Should().Be("{U}");
        CardColors.GetColors(offer).Should().Contain(ManaColor.Blue,
            "An Offer You Can't Refuse has blue in its cost {U}");
        offer.ManaCostValue.TotalValue.Should().Be(1);
    }

    [Fact]
    public void NamedCardFactory_DispatchByName_ReturnsOfferShape()
    {
        var dispatched = NamedCardFactory.Create("An Offer You Can't Refuse", _alice);

        dispatched.Should().BeOfType<Instant>();
        dispatched.Name.Should().Be("An Offer You Can't Refuse");
        dispatched.ManaCost.Should().Be("{U}");
    }

    // -----------------------------------------------------------------------
    // SpellDefinition shape
    // -----------------------------------------------------------------------

    [Fact]
    public void SpellDefinition_DeclaresSingleTargetNoncreatureSpellRequest()
    {
        var def = AnOfferYouCantRefuseFactory.BuildSpellDefinition(o => o, null, null);

        def.Modes.Should().BeEmpty();
        def.HasVariableX.Should().BeFalse();
        def.TargetRequests.Should().HaveCount(1);
        def.TargetRequests[0].MinTargets.Should().Be(1);
        def.TargetRequests[0].MaxTargets.Should().Be(1);
        def.TargetRequests[0].Description.Should().Contain("noncreature");
    }

    // -----------------------------------------------------------------------
    // Counter a noncreature spell + mint two Treasures for its controller
    // -----------------------------------------------------------------------

    [Fact]
    public async Task CountersNoncreatureSpell_AndGivesControllerTwoTreasures()
    {
        var offer = (Instant)_game.Game.CreateCard(_alice, "An Offer You Can't Refuse");
        _game.Place(_alice, offer, ZoneType.Hand);

        // Bob casts a noncreature spell (Lightning Bolt {R}).
        var bobBolt = new Instant("Lightning Bolt", "{R}") { Owner = _bob, Controller = _bob };
        var bobSpell = new Majik.Core.Spells.Spell(bobBolt, _bob);
        _stack.Push(bobSpell);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bobSpell });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, offer,
            AnOfferYouCantRefuseFactory.BuildSpellDefinition(o => o, _stack, _zones),
            agent, ctx,
            alternativeCost: null);

        _resolver.ResolveTop(_stack);

        bobBolt.Zone.Should().Be(ZoneType.Graveyard,
            "An Offer You Can't Refuse counters the noncreature spell (CR 701.5)");

        // CR 111.10 — the countered spell's CONTROLLER (Bob) gets two Treasures.
        var bobTreasures = _bob.Zones.Battlefield.GetCards()
            .Where(c => c.Name == "Treasure")
            .ToList();
        bobTreasures.Should().HaveCount(2,
            "the countered spell's controller creates two Treasure tokens");
        _alice.Zones.Battlefield.GetCards().Should().BeEmpty(
            "the Treasures go to the countered spell's controller, not the Offer's caster");
    }

    // -----------------------------------------------------------------------
    // Creature spell — no-op (CR 608.2b): no counter, no Treasures
    // -----------------------------------------------------------------------

    [Fact]
    public async Task DoesNotCounterCreatureSpell_NoTreasures()
    {
        var offer = (Instant)_game.Game.CreateCard(_alice, "An Offer You Can't Refuse");
        _game.Place(_alice, offer, ZoneType.Hand);

        // Bob casts a creature spell (Grizzly Bears {1}{G}).
        var bobBear = new Creature("Grizzly Bears", "{1}{G}", 2, 2) { Owner = _bob, Controller = _bob };
        var bobSpell = new Majik.Core.Spells.Spell(bobBear, _bob);
        _stack.Push(bobSpell);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bobSpell });
        agent.QueueMana(PaymentAnswer.Proposed);
        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        // CR 601.2c: the target is already illegal when the spell is cast, so
        // the cast is reversed and nothing happens to the target (#3667).
        var cast = () => _flow.CastAsync(
            _alice, offer,
            AnOfferYouCantRefuseFactory.BuildSpellDefinition(o => o, _stack, _zones),
            agent, ctx,
            alternativeCost: null);
        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a legal target*");

        // CR 601.2c — a creature spell is not a legal target; the cast is reversed.
        bobBear.Zone.Should().NotBe(ZoneType.Graveyard,
            "An Offer You Can't Refuse does not counter creature spells");
        _bob.Zones.Battlefield.GetCards().Where(c => c.Name == "Treasure")
            .Should().BeEmpty("no counter means no Treasures (CR 608.2b)");
    }
}
