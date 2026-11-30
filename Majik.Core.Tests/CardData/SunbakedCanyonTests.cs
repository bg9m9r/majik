using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="HorizonLandCycleFactory"/>.
///
/// Covers:
/// - Card identity (name, Land type, non-legendary)
/// - Two pay-1-life mana abilities ({R} + {W}) with life-cost activation gate
/// - Life total reduction on mana ability activation
/// - {1}, {T}, Sacrifice: Draw a card activated ability shape
/// - Draw effect moves top library card to hand
/// </summary>
public class SunbakedCanyonTests
{
    private readonly Player _alice = new("Alice", 20);

    [Fact]
    public void SunbakedCanyon_IsLand()
    {
        var land = HorizonLandCycleFactory.Create(_alice, new[] { "Sunbaked Canyon", "R", "W" });

        land.HasType(CardType.Land).Should().BeTrue();
    }

    [Fact]
    public void SunbakedCanyon_NameIsCorrect()
    {
        var land = HorizonLandCycleFactory.Create(_alice, new[] { "Sunbaked Canyon", "R", "W" });

        land.Name.Should().Be("Sunbaked Canyon");
    }

    [Fact]
    public void SunbakedCanyon_OwnerAndControllerAreSet()
    {
        var land = HorizonLandCycleFactory.Create(_alice, new[] { "Sunbaked Canyon", "R", "W" });

        land.Owner.Should().BeSameAs(_alice);
        land.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void SunbakedCanyon_HasTwoManaAbilities()
    {
        var land = HorizonLandCycleFactory.Create(_alice, new[] { "Sunbaked Canyon", "R", "W" });

        land.Abilities.OfType<ManaAbility>().Should().HaveCount(2,
            "one for {R} and one for {W}");
    }

    [Fact]
    public void SunbakedCanyon_HasRedManaAbility()
    {
        var land = HorizonLandCycleFactory.Create(_alice, new[] { "Sunbaked Canyon", "R", "W" });

        land.Abilities.OfType<ManaAbility>()
            .Should().ContainSingle(m => m.ManaGenerated.Red == 1 && m.ManaGenerated.White == 0);
    }

    [Fact]
    public void SunbakedCanyon_HasWhiteManaAbility()
    {
        var land = HorizonLandCycleFactory.Create(_alice, new[] { "Sunbaked Canyon", "R", "W" });

        land.Abilities.OfType<ManaAbility>()
            .Should().ContainSingle(m => m.ManaGenerated.White == 1 && m.ManaGenerated.Red == 0);
    }

    [Fact]
    public void SunbakedCanyon_ManaActivation_ReducesLifeByOne()
    {
        var alice = new Player("Alice", 20);
        var land = HorizonLandCycleFactory.Create(alice, new[] { "Sunbaked Canyon", "R", "W" });
        var white = land.Abilities.OfType<ManaAbility>().Single(m => m.ManaGenerated.White == 1);

        white.Activate();

        alice.LifeTotal.Should().Be(19);
    }

    [Fact]
    public void SunbakedCanyon_CannotActivateManaAt0Life()
    {
        var alice = new Player("Alice", 0);
        var land = HorizonLandCycleFactory.Create(alice, new[] { "Sunbaked Canyon", "R", "W" });
        var red = land.Abilities.OfType<ManaAbility>().Single(m => m.ManaGenerated.Red == 1);

        red.CanActivate().Should().BeFalse(
            "CR 119.4 — life equal to the cost can be paid (#3925); with less life it cannot");
    }

    [Fact]
    public void SunbakedCanyon_SacDrawAbility_HasThreeCosts()
    {
        var land = HorizonLandCycleFactory.Create(_alice, new[] { "Sunbaked Canyon", "R", "W" });
        var ability = land.Abilities.OfType<ActivatedAbility>().Single();

        ability.Costs.Should().HaveCount(3, "{1} + tap + sacrifice");
    }

    [Fact]
    public void SunbakedCanyon_SacDrawEffect_DrawsTopLibraryCard()
    {
        var alice = new Player("Alice", 20);
        var top = new Card("Top", "");
        alice.Zones.Library.AddCard(top);
        top.SetZone(ZoneType.Library);

        var land = HorizonLandCycleFactory.Create(alice, new[] { "Sunbaked Canyon", "R", "W" });
        var ability = land.Abilities.OfType<ActivatedAbility>().Single();
        foreach (var effect in ability.Effects) effect.Execute();

        alice.Zones.Hand.GetCards().Should().Contain(top);
        top.Zone.Should().Be(ZoneType.Hand);
    }
}
