using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class SagaMechanismInAGameTests
{
    private const string Fable = "Fable of the Mirror-Breaker";
    private static readonly string[] Mountains = ["Mountain", "Mountain", "Mountain"];

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task CastingFable_PutsLoreAndOffersPriorityForEachChapter(bool threeSeats, int expected)
    {
        var alice = new Seat(Hand: [Fable], Battlefield: expected == 2 ? [.. Mountains, "Doubling Season"] : Mountains);
        var table = threeSeats ? LiveTable.Create(alice, new Seat(), new Seat()) : LiveTable.Create(alice, new Seat());
        var fable = (Permanent)table.In(table.Alice, ZoneType.Hand, Fable);
        var placements = new List<(string, int)>();
        var mostChaptersOnStack = 0;
        table.Facade.EventBus.Subscribe<CounterAddedEvent>(e =>
        {
            if (ReferenceEquals(e.Target, fable))
                placements.Add((e.CounterType.Name, e.Amount));
        });

        await table.RunAsync(table.InMain(() => LiveTable.Cast(fable)), p =>
        {
            if (table.Facade.LiveStack.Top is ITriggeredAbility ability && ReferenceEquals(ability.Source, fable))
                mostChaptersOnStack = Math.Max(mostChaptersOnStack, table.StackCount);
            return null;
        });

        table.Problems.Should().BeEmpty();
        fable.Zone.Should().Be(ZoneType.Battlefield);
        placements.Should().Equal([("Lore", expected)]);
        mostChaptersOnStack.Should().Be(expected);
    }

    [Fact]
    public async Task OpponentCanDestroyFableInResponseToTheFinalChapter()
    {
        var table = LiveTable.Create(
            new Seat(Hand: [Fable], Battlefield: Mountains),
            new Seat(Hand: ["Disenchant"], Battlefield: ["Plains", "Plains"]));
        var fable = (Permanent)table.In(table.Alice, ZoneType.Hand, Fable);
        var disenchant = table.In(table.Bob, ZoneType.Hand, "Disenchant");
        table.PreferTargets.Add(fable.InstanceId);
        var responded = false;

        GameCommand? Respond(PromptDto prompt)
        {
            if (responded || fable.SagaState?.LoreCounters != 3 ||
                table.Facade.LiveStack.Top is not ITriggeredAbility ability || !ReferenceEquals(ability.Source, fable))
                return null;

            responded = true;
            return LiveTable.Cast(disenchant);
        }

        await table.RunAsync(table.InMain(() => LiveTable.Cast(fable)), Respond, maxTurns: 5);

        table.Problems.Should().BeEmpty();
        responded.Should().BeTrue();
        fable.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task TheirMainPhaseAdvancesABorrowedSagaForItsController()
    {
        var table = LiveTable.Create(new Seat(), new Seat(Battlefield: [Fable]));
        var fable = (Permanent)table.In(table.Bob, ZoneType.Battlefield, Fable);
        fable.ChangeController(table.Alice);
        var onStackForAlice = false;

        await table.RunAsync(p =>
        {
            if (table.Facade.LiveStack.Top is ITriggeredAbility ability && ReferenceEquals(ability.Source, fable))
                onStackForAlice |= ReferenceEquals(ability.Controller, table.Alice);
            return null;
        });

        table.Problems.Should().BeEmpty();
        fable.SagaState!.LoreCounters.Should().Be(1);
        onStackForAlice.Should().BeTrue();
    }

    [Fact]
    public async Task DoppelgangsFableCopyEntersWithItsOwnChapterOne()
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Doppelgang"], Battlefield: [Fable, "Forest", "Island", "Island", "Forest", "Forest"]),
            new Seat());
        var original = (Permanent)table.In(table.Alice, ZoneType.Battlefield, Fable);
        var doppelgang = table.In(table.Alice, ZoneType.Hand, "Doppelgang");
        table.PreferTargets.Add(original.InstanceId);

        await table.RunAsync(table.InMain(() => LiveTable.Cast(doppelgang, x: 1)));

        table.Problems.Should().BeEmpty();
        var copy = table.Alice.Zones.Battlefield.GetCards().OfType<Permanent>()
            .Should().ContainSingle(p => p.IsToken && p.GetEffectiveName() == Fable).Subject;
        copy.SagaState.Should().NotBeNull();
        copy.SagaState!.LoreCounters.Should().Be(1);
    }
}

