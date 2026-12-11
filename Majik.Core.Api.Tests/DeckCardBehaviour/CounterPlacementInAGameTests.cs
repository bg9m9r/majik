using FluentAssertions;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class CounterPlacementInAGameTests
{
    [Theory]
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
}
