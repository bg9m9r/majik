using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3741: flicker spells in a real game, deck-built and cast by a remote seat
/// on its own Grizzly Bears. The generic "exile target creature" template used
/// to bind them before their own definitions, so the creature was exiled for
/// good.
/// </summary>
public sealed class FlickerInAGameTests
{
    private static async Task<(LiveTable Table, Creature Bears, int ZoneChangesBefore)> Cast(string spell)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [spell], Battlefield: ["Grizzly Bears", "Plains", "Plains", "Plains", "Island"]),
            new Seat());
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        var before = bears.ZoneChangeCount;
        t.PreferTargets.Add(bears.InstanceId);
        var cast = false;
        await t.RunAsync(p =>
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(card);
        });
        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue();
        return (t, bears, before);
    }

    /// <summary>CR 400.7: the creature returns at once, as a new object.</summary>
    [Theory]
    [InlineData("Ephemerate")]
    [InlineData("Cloudshift")]
    [InlineData("Acrobatic Maneuver")]
    [InlineData("Splash Portal")]
    public async Task ReturnsTheCreatureAtOnce(string spell)
    {
        var (t, bears, before) = await Cast(spell);
        bears.Zone.Should().Be(ZoneType.Battlefield, $"{spell} returns it to the battlefield");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(bears);
        bears.ZoneChangeCount.Should().Be(before + 2, "it went to exile and back: a new object (CR 400.7)");
    }

    /// <summary>"At the beginning of the next end step, return that card to
    /// the battlefield under its owner's control with a +1/+1 counter on it."</summary>
    [Theory]
    [InlineData("Otherworldly Journey")]
    [InlineData("Long Road Home")]
    public async Task ReturnsTheCreatureAtTheNextEndStep_WithACounter(string spell)
    {
        var (t, bears, _) = await Cast(spell);
        bears.Zone.Should().Be(ZoneType.Battlefield, $"{spell} returns it at the beginning of the end step");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(bears);
        bears.Power.Should().Be(3, "it returns with a +1/+1 counter");
    }

    /// <summary>Rebound: Ephemerate cast from the hand is exiled as it
    /// resolves (CR 702.88a), not put into the graveyard.</summary>
    [Fact]
    public async Task Ephemerate_IsExiledWithRebound()
    {
        var (t, _, _) = await Cast("Ephemerate");
        t.In(t.Alice, ZoneType.Exile, "Ephemerate").Should().NotBeNull("rebound exiles it as it resolves");
    }
}
