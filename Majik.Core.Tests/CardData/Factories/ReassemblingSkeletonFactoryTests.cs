using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Tests for <see cref="ReassemblingSkeletonFactory"/>.
///
/// Reassembling Skeleton (Magic 2010, {1}{B}):
///   Creature — Skeleton Warrior 1/1.
///   "{1}{B}: Return this card from your graveyard to the battlefield
///    tapped."
///
/// Covers the identity. The graveyard ability is not the factory's: it is
/// built from the printed line and proved in a game by the zone-ability family.
/// </summary>
[Trait("Color", "B")]
public class ReassemblingSkeletonFactoryTests
{
    private readonly Player _alice = new("Alice", 20);

    [Fact]
    public void ReassemblingSkeleton_Identity()
    {
        var c = ReassemblingSkeletonFactory.Create(_alice);

        c.Name.Should().Be("Reassembling Skeleton");
        c.ManaCost.Should().Be("{1}{B}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSubtype(CardSubtype.Skeleton).Should().BeTrue();
        c.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
        c.BasePower.Should().Be(1);
        c.BaseToughness.Should().Be(1);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }


}
