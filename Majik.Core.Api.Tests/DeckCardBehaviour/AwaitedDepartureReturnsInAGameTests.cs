using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Layers;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "DeckCardBehaviour")]
public sealed class AwaitedDepartureReturnsInAGameTests
{
    [Theory]
    [InlineData("Disenchant")]
    [InlineData("Generous Gift")]
    public async Task Resolution_AsksTheOwnerBeforeReturningAndBeforeTheNextInstruction(string removal)
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Banishing Light"], Battlefield: ["Plains", "Plains", "Plains"]),
            new Seat(Hand: [removal], Battlefield: ["Plains", "Plains", "Plains"]),
            new Seat(Battlefield: ["Plague Engineer"]),
            new Seat());
        var light = table.In(table.Alice, ZoneType.Hand, "Banishing Light");
        var engineer = table.In(table.Carol, ZoneType.Battlefield, "Plague Engineer");
        var spell = table.In(table.Bob, ZoneType.Hand, removal);
        var trace = new List<string>();
        var recipients = new List<(Guid Seat, ZoneType Zone)>();

        table.PreferTargets.Add(engineer.InstanceId);
        table.PreferNames.Add("Elephant");
        table.ChoiceAnswer = prompt =>
        {
            if (prompt.ChoiceOptions?.FirstOrDefault(o => o.Label == "Elephant") is not { } option)
                return null;
            recipients.Add((prompt.PlayerId, engineer.Zone));
            trace.Add("choose");
            return new ChoiceCommand(prompt.ChoiceView!.Kind, [option.Id]);
        };
        table.Facade.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (ReferenceEquals(move.Card, engineer) && move.ToZone == ZoneType.Battlefield)
                trace.Add("return");
            if (move.Card.Name == "Elephant" && move.ToZone == ZoneType.Battlefield)
                trace.Add("create token");
        });

        await table.RunAsync(table.InMain(() => LiveTable.Cast(light)), prompt =>
        {
            if (prompt.PlayerId != table.Bob.Id || spell.Zone != ZoneType.Hand
                || engineer.Zone != ZoneType.Exile || table.StackCount != 0)
                return null;
            table.PreferTargets.Clear();
            table.PreferTargets.Add(light.InstanceId);
            return LiveTable.Cast(spell);
        });

        table.Problems.Should().BeEmpty();
        light.Zone.Should().Be(ZoneType.Graveyard);
        engineer.Zone.Should().Be(ZoneType.Battlefield);
        recipients.Should().Equal((table.Carol.Id, ZoneType.Exile));
        trace.Should().Equal(removal == "Generous Gift"
            ? ["choose", "return", "create token"]
            : new[] { "choose", "return" });
    }
}
