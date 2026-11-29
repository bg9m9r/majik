using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>CR 701.20 / CR 400.7 — who may see a card in its owner's hand.</summary>
public class HandRevealsTests
{
    private static (Player Owner, Player Other, ICard Card) InHand()
    {
        var owner = new Player("Owner", 20);
        var other = new Player("Other", 20);
        var card = new Instant("Shock", "{R}");
        card.SetOwner(owner);
        owner.Zones.Hand.AddCard(card);
        card.SetZone(ZoneType.Hand);
        return (owner, other, card);
    }

    private static void Move(Player owner, ICard card, ZoneType to)
    {
        owner.Zones.GetZone(card.Zone).RemoveCard(card);
        owner.Zones.GetZone(to).AddCard(card);
        card.SetZone(to);
    }

    [Fact]
    public void ARevealLastsUntilItsScopeEnds()
    {
        var (owner, other, card) = InHand();
        HandReveals.IsVisibleTo(card, other).Should().BeFalse();
        HandReveals.IsVisibleTo(card, owner).Should().BeTrue("the owner always sees their hand");

        var scope = HandReveals.RevealToAll(new[] { card });
        HandReveals.IsVisibleTo(card, other).Should().BeTrue();
        HandReveals.IsSeenByAnotherPlayer(card).Should().BeTrue();

        scope.Dispose();
        HandReveals.IsVisibleTo(card, other).Should().BeFalse();
        HandReveals.IsSeenByAnotherPlayer(card).Should().BeFalse();
    }

    [Fact]
    public void ALookShowsTheCardToTheLookerOnly()
    {
        var (owner, other, card) = InHand();
        var third = new Player("Third", 20);
        using var _ = HandReveals.ShowTo(other, new[] { card });
        HandReveals.IsVisibleTo(card, other).Should().BeTrue();
        HandReveals.IsVisibleTo(card, third).Should().BeFalse();
        HandReveals.IsSeenByAnotherPlayer(card).Should().BeTrue();
    }

    [Fact]
    public void TheOwnerLookingAtTheirOwnHand_IsNotSeenByAnotherPlayer()
    {
        var (owner, _, card) = InHand();
        using var __ = HandReveals.ShowTo(owner, new[] { card });
        HandReveals.IsSeenByAnotherPlayer(card).Should().BeFalse();
    }

    [Fact]
    public void AStaysRevealedCard_StopsBeingRevealedWhenItLeavesTheHand_AndDoesNotComeBackRevealed()
    {
        var (owner, other, card) = InHand();
        HandReveals.KeepRevealed(card);
        HandReveals.IsVisibleTo(card, other).Should().BeTrue();

        Move(owner, card, ZoneType.Graveyard);
        HandReveals.IsVisibleTo(card, other).Should().BeFalse();

        // CR 400.7 — back in the hand it is a new object, hidden again.
        Move(owner, card, ZoneType.Hand);
        HandReveals.IsVisibleTo(card, other).Should().BeFalse();
    }

    [Fact]
    public void OneEndingRevealDoesNotEndAnother()
    {
        var (_, other, card) = InHand();
        var first = HandReveals.RevealToAll(new[] { card });
        using var second = HandReveals.ShowTo(other, new[] { card });
        first.Dispose();
        HandReveals.IsVisibleTo(card, other).Should().BeTrue();
    }

    [Fact]
    public void ACardOutsideTheHandIsNotGranted()
    {
        var (owner, other, card) = InHand();
        Move(owner, card, ZoneType.Graveyard);
        using var _ = HandReveals.RevealToAll(new[] { card });
        Move(owner, card, ZoneType.Hand);
        HandReveals.IsVisibleTo(card, other).Should().BeFalse();
    }
}
