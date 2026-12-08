using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// Issue 4416 / CR 712.8a — a back-face object stands in for a double-faced
/// card that is in no zone. A copy of the game copies that card too, so a move
/// in the copy moves the copy's card and never the live one.
/// </summary>
public sealed class BackFaceStandInCloneTests
{
    [Fact]
    public void ABackFaceThatLeavesInACopy_MovesTheCopysCard()
    {
        var alice = new Player("Alice", 20);
        var front = new Creature("Front", manaCost: "{1}{R}", power: 1, toughness: 1);
        var back = new Artifact("Back", manaCost: "{2}{R}");
        front.ChangeOwner(alice);
        back.ChangeOwner(alice);
        alice.Zones.Hand.AddCard(front);
        ZoneService.StandInFace(front, back);
        new ZoneService(new EventBus()).MoveCard(back, ZoneType.Hand, ZoneType.Battlefield, alice);

        var cloned = GameStateCloner.Clone(new[] { alice });
        var copy = cloned.PlayerFor(alice);
        var copiedBack = copy.Zones.Battlefield.GetCards().Single();
        new ZoneService(new EventBus()).MoveCard(copiedBack, ZoneType.Battlefield, ZoneType.Graveyard);

        var copiedFront = copy.Zones.Graveyard.GetCards().Should().ContainSingle().Subject;
        copiedFront.Should().NotBeSameAs(front);
        copiedFront.InstanceId.Should().Be(front.InstanceId);
        front.Zone.Should().Be(ZoneType.None, "the live card is still set aside");
        alice.Zones.Battlefield.GetCards().Should().Equal(back);
        alice.Zones.Graveyard.GetCards().Should().BeEmpty();
    }
}
