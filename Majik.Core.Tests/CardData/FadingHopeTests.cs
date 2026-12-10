using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Keywords;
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
/// End-to-end tests for Fading Hope ({U}).
/// Oracle: "Return target creature to its owner's hand. If its mana value was
/// 3 or less, scry 1."
///
/// A conditional-scry bounce — <see cref="UnsummonFactory"/> with a scry-1
/// rider gated on the bounced creature's mana value being 3 or less
/// (captured before the zone move, CR 608.2g). CR 608.2b: an illegal target
/// at resolution makes the whole effect (bounce + scry) do nothing.
/// </summary>
[Collection(nameof(StaticRegistryCollection))]
public class FadingHopeTests
{
    private IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private readonly SpellCastFlow _flow;
    private ZoneService _zones => _game.Services.Zones;
    private StackResolver _resolver => _game.Services.Resolver;
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    public FadingHopeTests()
    {
        _flow = new SpellCastFlow(_stack, _zones, _bus);
    }

    [Fact]
    public void Create_HasInstantShape_Blue()
    {
        var card = (Instant)_game.Game.CreateCard(_alice, "Fading Hope");

        card.Name.Should().Be("Fading Hope");
        card.HasType(CardType.Instant).Should().BeTrue();
        CardColors.GetColors(card).Should().Contain(ManaColor.Blue);
        card.ManaCostValue.TotalValue.Should().Be(1);
    }

    [Fact]
    public void NamedCardFactory_DispatchByName_ReturnsShape()
    {
        var dispatched = NamedCardFactory.Create("Fading Hope", _alice);

        dispatched.Should().BeOfType<Instant>();
        dispatched.Name.Should().Be("Fading Hope");
        dispatched.ManaCost.Should().Be("{U}");
    }

    [Fact]
    public async Task ReturnsTargetCreatureToOwnersHand_AndScriesWhenMv3OrLess()
    {
        // MV 2 creature → bounce + scry 1.
        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2) { Owner = _bob, Controller = _bob };
        _game.Place(_bob, bear);

        // Seed Alice's library so the scry has something to look at.
        var topCard = new Instant("Top Card", "{U}") { Owner = _alice, Controller = _alice };
        var secondCard = new Instant("Second Card", "{U}") { Owner = _alice, Controller = _alice };
        _game.Place(_alice, topCard, ZoneType.Library);
        _game.Place(_alice, secondCard, ZoneType.Library);

        var card = (Instant)_game.Game.CreateCard(_alice, "Fading Hope");
        _game.Place(_alice, card, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bear });
        agent.QueueMana(PaymentAnswer.Proposed);
        // Scry decision: put the peeked top card on the bottom.
        agent.QueueScryDecision(new ScryAction.ScryDecision(
            ToBottom: new ICard[] { topCard },
            TopOrder: Array.Empty<ICard>()));
        _game.SetAgent(_alice, agent);

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, card, FadingHopeFactory.BuildDefinition(_alice, _zones), agent, ctx, alternativeCost: null);

        _resolver.ResolveTop(_stack);

        // Bounce happened.
        bear.Zone.Should().Be(ZoneType.Hand);
        _bob.Zones.Hand.GetCards().Should().Contain(bear);
        _bob.Zones.Battlefield.GetCards().Should().NotContain(bear);

        // Scry happened: top card was bottomed, so the second card is now on top.
        _alice.Zones.Library.GetCards().First().Should().BeSameAs(secondCard);
        _alice.Zones.Library.GetCards().Last().Should().BeSameAs(topCard);
    }

    [Fact]
    public async Task BouncesButDoesNotScry_WhenMvGreaterThan3()
    {
        // MV 5 creature → bounce only, no scry.
        var dragon = new Creature("Big Dragon", "{4}{R}", 5, 5) { Owner = _bob, Controller = _bob };
        _game.Place(_bob, dragon);

        var topCard = new Instant("Top Card", "{U}") { Owner = _alice, Controller = _alice };
        var secondCard = new Instant("Second Card", "{U}") { Owner = _alice, Controller = _alice };
        _game.Place(_alice, topCard, ZoneType.Library);
        _game.Place(_alice, secondCard, ZoneType.Library);

        var card = (Instant)_game.Game.CreateCard(_alice, "Fading Hope");
        _game.Place(_alice, card, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)dragon });
        agent.QueueMana(PaymentAnswer.Proposed);
        // Queue a scry decision that, if (incorrectly) consumed, would reorder
        // the library — proving the scry did NOT fire when it stays untouched.
        agent.QueueScryDecision(new ScryAction.ScryDecision(
            ToBottom: new ICard[] { topCard },
            TopOrder: Array.Empty<ICard>()));
        _game.SetAgent(_alice, agent);

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, card, FadingHopeFactory.BuildDefinition(_alice, _zones), agent, ctx, alternativeCost: null);

        _resolver.ResolveTop(_stack);

        // Bounce happened.
        dragon.Zone.Should().Be(ZoneType.Hand);
        _bob.Zones.Hand.GetCards().Should().Contain(dragon);

        // No scry: library order unchanged (top card still on top).
        _alice.Zones.Library.GetCards().First().Should().BeSameAs(topCard);
        _alice.Zones.Library.GetCards().Last().Should().BeSameAs(secondCard);
    }

    [Fact]
    public async Task ScriesWhenMvExactly3()
    {
        // MV exactly 3 → boundary case, still scries.
        var golem = new Creature("Three Drop", "{2}{U}", 3, 3) { Owner = _bob, Controller = _bob };
        _game.Place(_bob, golem);

        var topCard = new Instant("Top Card", "{U}") { Owner = _alice, Controller = _alice };
        var secondCard = new Instant("Second Card", "{U}") { Owner = _alice, Controller = _alice };
        _game.Place(_alice, topCard, ZoneType.Library);
        _game.Place(_alice, secondCard, ZoneType.Library);

        var card = (Instant)_game.Game.CreateCard(_alice, "Fading Hope");
        _game.Place(_alice, card, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)golem });
        agent.QueueMana(PaymentAnswer.Proposed);
        agent.QueueScryDecision(new ScryAction.ScryDecision(
            ToBottom: new ICard[] { topCard },
            TopOrder: Array.Empty<ICard>()));
        _game.SetAgent(_alice, agent);

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        await _flow.CastAsync(
            _alice, card, FadingHopeFactory.BuildDefinition(_alice, _zones), agent, ctx, alternativeCost: null);

        _resolver.ResolveTop(_stack);

        golem.Zone.Should().Be(ZoneType.Hand);
        // Scry fired: top card bottomed.
        _alice.Zones.Library.GetCards().First().Should().BeSameAs(secondCard);
    }

    [Fact]
    public async Task NoOp_WhenTargetNotOnBattlefieldAtResolution()
    {
        var bear = new Creature("Grizzly Bears", "{1}{G}", 2, 2) { Owner = _bob, Controller = _bob };
        _game.Place(_bob, bear, ZoneType.Graveyard);

        var topCard = new Instant("Top Card", "{U}") { Owner = _alice, Controller = _alice };
        var secondCard = new Instant("Second Card", "{U}") { Owner = _alice, Controller = _alice };
        _game.Place(_alice, topCard, ZoneType.Library);
        _game.Place(_alice, secondCard, ZoneType.Library);

        var card = (Instant)_game.Game.CreateCard(_alice, "Fading Hope");
        _game.Place(_alice, card, ZoneType.Hand);

        var agent = new ScriptedAgent();
        agent.QueueTargets(new[] { (object)bear });
        agent.QueueMana(PaymentAnswer.Proposed);
        _game.SetAgent(_alice, agent);

        var ctx = new GameContext(_alice, new[] { _alice, _bob }, _alice, 1, StepStateType.PreCombatMain, _stack);

        // CR 601.2c: the target is already illegal when the spell is cast, so
        // the cast is reversed and nothing happens to the target (#3667).
        var cast = () => _flow.CastAsync(
            _alice, card, FadingHopeFactory.BuildDefinition(_alice, _zones), agent, ctx, alternativeCost: null);
        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a legal target*");

        bear.Zone.Should().Be(ZoneType.Graveyard, because: "the cast was reversed (CR 601.2c)");
        _bob.Zones.Hand.GetCards().Should().NotContain(bear);
        // No scry either — library untouched.
        _alice.Zones.Library.GetCards().First().Should().BeSameAs(topCard);
    }
}
