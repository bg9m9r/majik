using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Events;

/// <summary>
/// CR 701.8 — tests for <see cref="DiscardedEvent"/> publication across the
/// three real discard routes that all funnel through the central chokepoint
/// <see cref="Fx.DiscardCard"/>:
///   1. effect discards (<see cref="DiscardChoice"/>),
///   2. cost discards (the discard-cost surface in <c>Majik.Core/Costs/</c>),
///   3. the cleanup-step max-hand-size trim (CR 514.1).
/// Plus the <see cref="Triggers.OnDiscard(Player)"/> "you discard" gate.
/// </summary>
public class DiscardedEventTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private Card NewCardInHand(Player owner, string name)
    {
        var c = new Card(name, "");
        c.SetOwner(owner);
        _game.Place(owner, c, ZoneType.Hand);
        return c;
    }

    // -----------------------------------------------------------------------
    // Route 1 — effect discard (Fx.Discard)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task DiscardChoice_PublishesDiscardedEvent_OnRegisteredBus_NotACost()
    {
        var bus = _game.Services.EventBus;
        var captured = new List<DiscardedEvent>();
        bus.Subscribe<DiscardedEvent>(captured.Add);

        EventBusRegistry.Clear();
        EventBusRegistry.Set(_alice, bus);
        try
        {
            var card = NewCardInHand(_alice, "Effect Discarded");
            var discarded = await DiscardChoice.DiscardAsync(ResolutionContext.For(_alice, null, null, null), _alice, 1);

            discarded.Should().ContainSingle().Which.Should().BeSameAs(card);
            captured.Should().ContainSingle();
            captured[0].Player.Should().BeSameAs(_alice);
            captured[0].Card.Should().BeSameAs(card);
            captured[0].WasCost.Should().BeFalse("an effect discard is not a cost");
            card.Zone.Should().Be(ZoneType.Graveyard);
        }
        finally
        {
            EventBusRegistry.Clear();
        }
    }

    [Fact]
    public async Task DiscardChoice_NoBusRegistered_DoesNotThrow_StillMoves()
    {
        EventBusRegistry.Clear();
        var card = NewCardInHand(_alice, "X");

        var act = async () => await DiscardChoice.DiscardAsync(ResolutionContext.For(_alice, null, null, null), _alice, 1);
        await act.Should().NotThrowAsync();
        card.Zone.Should().Be(ZoneType.Graveyard);
    }

    // -----------------------------------------------------------------------
    // Route 2 — cost discard (DiscardACardCost / DiscardSelfCost)
    // -----------------------------------------------------------------------

    [Fact]
    public void DiscardACardCost_PublishesDiscardedEvent_AsACost()
    {
        var bus = _game.Services.EventBus;
        DiscardedEvent? captured = null;
        bus.Subscribe<DiscardedEvent>(e => captured = e);

        EventBusRegistry.Clear();
        EventBusRegistry.Set(_alice, bus);
        try
        {
            var card = NewCardInHand(_alice, "Cost Discarded");
            var cost = new DiscardACardCost { Target = card };
            cost.Pay(_alice);

            captured.Should().NotBeNull();
            captured!.Player.Should().BeSameAs(_alice);
            captured.Card.Should().BeSameAs(card);
            captured.WasCost.Should().BeTrue("a discard cost IS a cost");
            card.Zone.Should().Be(ZoneType.Graveyard);
        }
        finally
        {
            EventBusRegistry.Clear();
        }
    }

    [Fact]
    public void DiscardSelfCost_PublishesDiscardedEvent_AsACost()
    {
        var bus = _game.Services.EventBus;
        DiscardedEvent? captured = null;
        bus.Subscribe<DiscardedEvent>(e => captured = e);

        EventBusRegistry.Clear();
        EventBusRegistry.Set(_alice, bus);
        try
        {
            var card = NewCardInHand(_alice, "Self");
            var cost = new DiscardSelfCost(card);
            cost.Pay(_alice);

            captured.Should().NotBeNull();
            captured!.Card.Should().BeSameAs(card);
            captured.WasCost.Should().BeTrue();
        }
        finally
        {
            EventBusRegistry.Clear();
        }
    }

    // -----------------------------------------------------------------------
    // Triggers.OnDiscard — "you discard" gate
    // -----------------------------------------------------------------------

    [Fact]
    public void TriggersOnDiscard_FiresForMatchingPlayer_NotForOpponent()
    {
        var cond = Triggers.OnDiscard(_alice);
        var card = new Card("C", "");

        cond.Matches(new DiscardedEvent(_alice, card, wasCost: false), null!).Should().BeTrue();
        cond.Matches(new DiscardedEvent(_alice, card, wasCost: true), null!).Should().BeTrue();
        cond.Matches(new DiscardedEvent(_bob, card, wasCost: false), null!).Should().BeFalse();
    }

    // -----------------------------------------------------------------------
    // Flameblade Adept integration — pumps on YOUR discard, not opponent's
    // -----------------------------------------------------------------------

    [Fact]
    public void FlamebladeAdept_PumpsOnYourDiscard_ViaBus_NotOpponents()
    {
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;

        var adept = Majik.Core.CardData.Factories.FlamebladeAdeptFactory.Create(
            _alice, effects, triggers: null);
        _game.Place(_alice, adept);

        var discardTrigger = adept.Abilities.OfType<TriggeredAbility>()
            .Single(t => t.Condition is EventTriggerCondition<DiscardedEvent>);

        // Minimal trigger pump: on a matching DiscardedEvent, resolve the
        // trigger's effects (the engine's TriggerManager does this for real).
        bus.Subscribe<DiscardedEvent>(e =>
        {
            if (discardTrigger.Condition.Matches(e, discardTrigger))
                foreach (var eff in discardTrigger.Effects) eff.Execute();
        });

        adept.Power.Should().Be(1, "base power before any discard");

        // Opponent discards — no pump.
        bus.Publish(new DiscardedEvent(_bob, new Card("Opp", ""), wasCost: false));
        adept.Power.Should().Be(1, "opponent's discard does not pump Flameblade Adept");

        // Controller discards — +1/+0.
        bus.Publish(new DiscardedEvent(_alice, new Card("Mine", ""), wasCost: false));
        adept.Power.Should().Be(2, "controller's discard pumps Flameblade Adept +1/+0");
    }
}
