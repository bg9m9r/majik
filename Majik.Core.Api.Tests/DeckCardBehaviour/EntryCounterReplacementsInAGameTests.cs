using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4425 — CR 122.6: the counters a permanent enters with are "put" on it, so
/// the counter-placement replacements apply to them (CR 614.12); with two or
/// more that apply, the entering permanent's controller orders them
/// (CR 616.1). Real games, deck-built cards, through the facade.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class EntryCounterReplacementsInAGameTests
{
    [Fact]
    public async Task WalkingBallista_XIsOne_WithDoublingSeason_EntersWithTwoCounters()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista"], Battlefield: ["Doubling Season", "Wastes", "Wastes"]),
            new Seat());
        var ballista = (Permanent)t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        var seen = new List<int>();
        t.Observe = _ => { if (ballista.Zone == ZoneType.Battlefield) seen.Add(ballista.Counters.Count(CounterType.PlusOnePlusOne)); };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, 1)));

        t.Problems.Should().BeEmpty();
        ballista.Zone.Should().Be(ZoneType.Battlefield);
        seen.Should().NotBeEmpty();
        seen[0].Should().Be(2, "Doubling Season doubles the X counters it enters with (CR 122.6, 614.12)");
        OrderPrompts(t).Should().BeEmpty("one replacement: there is no order to choose");
    }

    [Theory]
    [InlineData(0, 4)] // Hardened Scales first: 1 + 1 = 2, doubled = 4
    [InlineData(1, 3)] // Doubling Season first: 1 * 2 = 2, plus one = 3
    public async Task WalkingBallista_XIsOne_WithHardenedScalesAndDoublingSeason_ControllerChoosesTheOrder(
        int answer, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista"],
                Battlefield: ["Hardened Scales", "Doubling Season", "Wastes", "Wastes"]),
            new Seat());
        var ballista = (Permanent)t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        var seen = new List<int>();
        t.Observe = _ => { if (ballista.Zone == ZoneType.Battlefield) seen.Add(ballista.Counters.Count(CounterType.PlusOnePlusOne)); };
        t.ModeAnswer = answer;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, 1)));

        t.Problems.Should().BeEmpty();
        var order = OrderPrompts(t).Should().ContainSingle(
            "two replacements apply and the order changes the result: its controller chooses (CR 616.1)").Subject;
        order.PlayerId.Should().Be(t.Alice.Id);
        order.ModeOptions!.Select(o => o.Text).Should().Equal(
            "Hardened Scales, then Doubling Season: Walking Ballista enters with 4 +1/+1 counters",
            "Doubling Season, then Hardened Scales: Walking Ballista enters with 3 +1/+1 counters");
        seen.Should().NotBeEmpty();
        seen[0].Should().Be(expected);
        seen.Should().OnlyContain(n => n == expected);
    }

    [Fact]
    public async Task VividLand_WithDoublingSeason_EntersWithFourChargeCounters()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Vivid Crag"], Battlefield: ["Doubling Season"]), new Seat());
        var land = (Permanent)t.In(t.Alice, ZoneType.Hand, "Vivid Crag");
        var seen = new List<int>();
        t.Observe = _ => { if (land.Zone == ZoneType.Battlefield) seen.Add(land.Counters.Count(CounterType.Charge)); };

        await t.RunAsync(t.InMain(() => new PlayLandCommand(land.InstanceId)));

        t.Problems.Should().BeEmpty();
        land.Zone.Should().Be(ZoneType.Battlefield);
        seen.Should().NotBeEmpty();
        seen[0].Should().Be(4, "charge counters it enters with are put on it too (CR 122.6)");
        seen.Should().OnlyContain(n => n == 4);
    }

    [Fact]
    public async Task ChaliceOfTheVoid_XIsOne_WithDoublingSeason_HasTwoCounters_AtTheFirstPriorityAfterItResolves()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Chalice of the Void"], Battlefield: ["Doubling Season", "Wastes", "Wastes"]),
            new Seat());
        var chalice = (Permanent)t.In(t.Alice, ZoneType.Hand, "Chalice of the Void");
        var seen = new List<(int Charge, int Stack)>();
        t.Observe = _ =>
        {
            if (chalice.Zone == ZoneType.Battlefield) seen.Add((chalice.Counters.Count(CounterType.Charge), t.StackCount));
        };

        await t.RunAsync(t.InMain(() => LiveTable.Cast(chalice, 1)));

        t.Problems.Should().BeEmpty();
        seen.Should().NotBeEmpty();
        seen[0].Should().Be((2, 0), "it enters with both counters: no priority window with fewer, no trigger on the stack");
        seen.Should().OnlyContain(s => s.Charge == 2);
    }

    [Fact]
    public async Task WalkingBallista_XIsOne_WithWindingConstrictor_EntersWithTwoCounters()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista"], Battlefield: ["Winding Constrictor", "Wastes", "Wastes"]),
            new Seat());
        var ballista = (Permanent)t.In(t.Alice, ZoneType.Hand, "Walking Ballista");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, 1)));

        t.Problems.Should().BeEmpty();
        ballista.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
    }

    [Fact]
    public async Task OpponentsDoublingSeason_DoesNotDoubleYourEntryCounters()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista"], Battlefield: ["Wastes", "Wastes"]),
            new Seat(Battlefield: ["Doubling Season"]));
        var ballista = (Permanent)t.In(t.Alice, ZoneType.Hand, "Walking Ballista");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, 1)));

        t.Problems.Should().BeEmpty();
        ballista.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "\"a permanent you control\"");
    }

    private static List<Majik.Core.Api.Dtos.PromptDto> OrderPrompts(LiveTable t)
    {
        lock (t.Prompts)
            return t.Prompts.Where(p => p.ModeOptions is { Count: > 0 } m && m.Any(o => o.Text.Contains(", then ")))
                .ToList();
    }
}
