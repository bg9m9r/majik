using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class CounterPlacementInAGameTests
{
    [Theory]
    [Validates("Vorinclex, Monstrous Raider", 2)]
    [Validates("Vorinclex, Monstrous Raider", 3)]
    [InlineData("Vorinclex, Monstrous Raider", true, 2, 2)]
    [InlineData("Vorinclex, Monstrous Raider", false, 0, 0)]
    [InlineData("Doubling Season", true, 2, 1)]
    public async Task LoreOnEntryAndAtPrecombatMain(string source, bool aliceControls, int entry, int main)
    {
        const string name = "Fable of the Mirror-Breaker";
        string[] lands = ["Mountain", "Mountain", "Mountain"];
        var table = LiveTable.Create(
            new Seat(Hand: [name], Battlefield: aliceControls ? [.. lands, source] : lands),
            new Seat(Battlefield: aliceControls ? [] : [source]));
        var fable = table.In(table.Alice, ZoneType.Hand, name);
        var placements = new List<int>();
        table.Facade.EventBus.Subscribe<CounterAddedEvent>(e =>
        {
            if (e.Target == fable && e.CounterType.Name == "Lore") placements.Add(e.Amount);
        });
        await table.RunAsync(table.InMain(() => LiveTable.Cast(fable)), maxTurns: 3);
        table.Problems.Should().BeEmpty();
        placements.Should().Equal(new[] { entry, main }.Where(n => n > 0));
        if (entry == 0) fable.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory]
    [InlineData(true, 6)]
    [InlineData(false, 1)]
    public async Task ThreeEnergyCountersAreDoubledOrHalvedByWhoPutsThem(bool aliceControls, int expected)
    {
        const string vorinclex = "Vorinclex, Monstrous Raider";
        const string virtuoso = "Whirler Virtuoso";
        var table = LiveTable.Create(new Seat(Hand: [virtuoso],
            Battlefield: aliceControls ? [vorinclex, "Island", "Mountain", "Forest"] : ["Island", "Mountain", "Forest"]),
            new Seat(Battlefield: aliceControls ? [] : [vorinclex]));
        await table.RunAsync(table.InMain(() => LiveTable.Cast(table.In(table.Alice, ZoneType.Hand, virtuoso))));
        table.Problems.Should().BeEmpty();
        table.Alice.EnergyCounters.Should().Be(expected);
    }
}
