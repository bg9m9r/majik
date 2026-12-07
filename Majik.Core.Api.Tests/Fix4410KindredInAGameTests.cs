using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>#4410 — Kindred is a card type (CR 205.2a), in a real game.</summary>
public sealed class Fix4410KindredInAGameTests
{
    [Fact]
    public async Task AKindredInstantInTheGraveyard_CountsAsTwoCardTypesForDelirium()
    {
        // Mountain (Land) + Grizzly Bears (Creature) + Tarfire (Kindred, Instant) = four types.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Dragon's Rage Channeler" }, Battlefield: new[] { "Mountain" },
                Graveyard: new[] { "Tarfire", "Grizzly Bears", "Mountain" }),
            new Seat());
        var channeler = t.In(t.Alice, ZoneType.Hand, "Dragon's Rage Channeler");
        var tarfire = t.In(t.Alice, ZoneType.Graveyard, "Tarfire");
        var sent = false;

        await t.RunAsync(_ =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            return LiveTable.Cast(channeler);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        var me = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id);
        var onBattlefield = me.Battlefield.Cards.Single(c => c.InstanceId == channeler.InstanceId);
        onBattlefield.Power.Should().Be(3, "delirium gives +2/+2 (four card types among the three cards)");
        onBattlefield.Toughness.Should().Be(3);
        var inGraveyard = me.Graveyard.Cards.Single(c => c.InstanceId == tarfire.InstanceId);
        inGraveyard.Types.Should().BeEquivalentTo("Kindred", "Instant");
        inGraveyard.Subtypes.Should().BeEquivalentTo("Goblin");
    }
}
