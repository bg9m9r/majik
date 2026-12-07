using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4050 — "enters with N counters" is a replacement (CR 122.6, 614.1c), proved
/// in real games with deck-built cards: the permanent is carrying its counters
/// the first time any player gets priority after it enters. (Chalice of the
/// Void: <c>EldraziTronArtifactsInAGameTests.ChaliceAtOne_NoPlayerCanRespondToItWithoutItsCounter_OpponentsBoltInResponseIsCountered</c>.)
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EntersWithCountersInAGameTests
{
    [Theory]
    [InlineData("Vivid Crag")]
    [InlineData("Vivid Creek")]
    [InlineData("Vivid Grove")]
    [InlineData("Vivid Marsh")]
    [InlineData("Vivid Meadow")]
    public async Task VividLand_Played_EntersTappedWithTwoChargeCounters_BeforeAnyPlayerGetsPriority(string name)
    {
        var t = LiveTable.Create(new Seat(Hand: [name]), new Seat());
        var land = (Permanent)t.In(t.Alice, ZoneType.Hand, name);
        var seen = new List<(int Charge, bool Tapped, int Stack)>();
        t.Observe = _ =>
        {
            if (land.Zone == ZoneType.Battlefield) seen.Add((land.Counters.Count(CounterType.Charge), land.IsTapped, t.StackCount));
        };
        await t.RunAsync(t.InMain(() => new PlayLandCommand(land.InstanceId)));

        t.Problems.Should().BeEmpty();
        land.Zone.Should().Be(ZoneType.Battlefield);
        seen.Should().NotBeEmpty();
        seen[0].Should().Be((2, true, 0),
            "it enters tapped with two charge counters (CR 614.1c): the first prompt after it lands already sees them, and no trigger is waiting to add them");
        seen.Should().OnlyContain(s => s.Charge == 2, "nothing adds a second pair later");
    }

    [Fact]
    public async Task ChaliceOfTheVoid_CastForOne_HasItsCounter_AtTheFirstPriorityAfterItResolves()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Chalice of the Void"], Battlefield: ["Wastes", "Wastes"]), new Seat());
        var chalice = (Permanent)t.In(t.Alice, ZoneType.Hand, "Chalice of the Void");
        var seen = new List<(int Charge, int Stack)>();
        t.Observe = _ =>
        {
            if (chalice.Zone == ZoneType.Battlefield) seen.Add((chalice.Counters.Count(CounterType.Charge), t.StackCount));
        };
        await t.RunAsync(t.InMain(() => LiveTable.Cast(chalice, 1)));

        t.Problems.Should().BeEmpty();
        seen.Should().NotBeEmpty();
        seen[0].Should().Be((1, 0), "CR 122.6, 614.1c: no window with zero counters, and no trigger left on the stack");
        seen.Should().OnlyContain(s => s.Charge == 1);
    }
}
