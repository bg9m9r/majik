using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;

using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// End-to-end verification of the Miracle reveal-on-draw hook (CR 702.94b):
/// the live <see cref="TurnDriver"/> subscribes to <see cref="CardDrawnEvent"/>
/// and, when the FIRST card a player drew this turn carries a printed miracle
/// cost, opens its one-shot miracle window
/// (<see cref="Majik.Core.Cards.Card.RuntimeMiracleCost"/>) so its controller
/// may cast it from hand for the miracle cost via
/// <see cref="Majik.Core.Costs.MiracleAlternativeCost"/>.
///
/// Proves: (a) the first draw of a miracle card opens the window at the
/// miracle cost, (b) a SECOND draw the same turn does NOT open a window
/// (the "first card you drew this turn" gate), and (c) a non-miracle first
/// draw opens nothing.
/// </summary>
public class MiracleDrawHookTests
{
    // The game's own driver is the subscriber under test.
    private readonly TestGame _game = new();
    private IEventBus _bus => _game.Services.EventBus;
    private Player _alice => _game.Alice;

    [Fact]
    public void FirstMiracleDraw_OpensMiracleWindowAtMiracleCost()
    {

        var terminus = TerminusFactory.Create(_alice);
        InHand(_alice, terminus);

        _bus.Publish(new CardDrawnEvent(terminus, _alice));

        terminus.RuntimeMiracleCost.Should().Be(ManaCost.Parse("{W}"),
            "the first card drawn this turn that has a miracle cost opens its window (CR 702.94b)");
    }

    [Fact]
    public void SecondMiracleDraw_SameTurn_DoesNotOpenWindow()
    {

        var firstDraw = TerminusFactory.Create(_alice);
        var secondDraw = TerminusFactory.Create(_alice);
        InHand(_alice, firstDraw);
        InHand(_alice, secondDraw);

        _bus.Publish(new CardDrawnEvent(firstDraw, _alice));   // 1st card this turn
        _bus.Publish(new CardDrawnEvent(secondDraw, _alice));  // 2nd card this turn

        firstDraw.RuntimeMiracleCost.Should().Be(ManaCost.Parse("{W}"));
        secondDraw.RuntimeMiracleCost.Should().BeNull(
            "miracle only triggers on the FIRST card drawn this turn (CR 702.94b)");
    }

    [Fact]
    public void NonMiracleFirstDraw_OpensNoWindow()
    {

        var plain = new Majik.Core.Cards.Instant("Lightning Bolt", "{R}");
        InHand(_alice, plain);

        _bus.Publish(new CardDrawnEvent(plain, _alice));

        plain.RuntimeMiracleCost.Should().BeNull();
    }

    private void InHand(Player owner, Majik.Core.Cards.Card card) =>
        _game.Place(owner, card, ZoneType.Hand);
}
