using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Primitives;

/// <summary>#4616 — the tap and untap funnel.</summary>
public class FxTapUntapTests
{
    private readonly TestGame _game = new();

    private Creature Bear(ZoneType zone = ZoneType.Battlefield)
    {
        var player = _game.Alice;
        var bear = new Creature("Bear", "{1}{G}", 2, 2);
        bear.SetOwner(player);
        bear.SetController(player);
        _game.Place(player, bear, zone);
        return bear;
    }

    [Fact]
    public void Tap_AndUntap_SayWhetherAnythingChanged() // CR 701.26a-b
    {
        var bear = Bear();

        Fx.Tap(bear, bear.Controller).Should().BeTrue();
        Fx.Tap(bear, bear.Controller).Should().BeFalse();
        Fx.Untap(bear).Should().BeTrue();
        Fx.Untap(bear).Should().BeFalse();
    }

    [Fact]
    public void Tap_AsACost_RefusesATappedPermanent() // CR 107.5, 118.3
    {
        var bear = Bear();
        Fx.Tap(bear, bear.Controller, asCost: true);

        var again = () => Fx.Tap(bear, bear.Controller, asCost: true);

        again.Should().Throw<InvalidOperationException>();
    }

    [Theory] // CR 110.5d — only a permanent is tapped.
    [InlineData(ZoneType.Graveyard)]
    [InlineData(ZoneType.Hand)]
    [InlineData(ZoneType.Exile)]
    public void Tap_DoesNothingToACardThatIsNotAPermanent(ZoneType zone)
    {
        var bear = Bear(zone);

        Fx.Tap(bear, bear.Controller).Should().BeFalse();

        bear.IsTapped.Should().BeFalse();
    }

    [Fact]
    public void Untap_WithStunCounters_RemovesOneInstead() // CR 122.1d
    {
        var bear = Bear();
        Fx.Tap(bear, bear.Controller);
        bear.Counters.Add(CounterType.Stun, 2);

        Fx.Untap(bear).Should().BeFalse();

        bear.IsTapped.Should().BeTrue();
        bear.Counters.Count(CounterType.Stun).Should().Be(1);
    }
}
