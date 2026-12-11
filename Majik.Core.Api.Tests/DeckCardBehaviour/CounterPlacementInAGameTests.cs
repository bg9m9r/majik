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
    [InlineData("Vorinclex, Monstrous Raider", "Doubling Season")]
    [InlineData("Doubling Season", "Vorinclex, Monstrous Raider")]
    public async Task PrecombatMainRechecksReplacementsAfterVorinclex(string first, string second)
    {
        const string name = "Fable of the Mirror-Breaker";
        var table = LiveTable.Create(new Seat(Battlefield: [name, first, second]), new Seat());
        var fable = table.In(table.Alice, ZoneType.Battlefield, name);
        var placements = new List<int>();
        table.Facade.EventBus.Subscribe<CounterAddedEvent>(e =>
        {
            if (e.Target == fable && e.CounterType.Name == "Lore") placements.Add(e.Amount);
        });

        await table.RunAsync(_ => null);
        table.Problems.Should().BeEmpty();
        placements.Should().Equal(4);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public async Task SagaControllerOrdersSeasonAndOpposingVorinclexOnEntry(int answer, int lore)
    {
        const string name = "Fable of the Mirror-Breaker";
        var table = LiveTable.Create(
            new Seat(Hand: [name], Battlefield: ["Doubling Season", "Mountain", "Mountain", "Mountain"]),
            new Seat(Battlefield: ["Vorinclex, Monstrous Raider"]));
        var fable = (Majik.Core.Cards.Permanent)table.In(table.Alice, ZoneType.Hand, name);
        table.ModeAnswer = answer;

        await table.RunAsync(table.InMain(() => LiveTable.Cast(fable)));

        table.Problems.Should().BeEmpty();
        fable.SagaState!.LoreCounters.Should().Be(lore);
        var order = table.Prompts.Where(p => p.ModeOptions?.Any(o => o.Text.Contains("Doubling Season")) == true)
            .Should().ContainSingle().Subject;
        order.PlayerId.Should().Be(table.Alice.Id);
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
