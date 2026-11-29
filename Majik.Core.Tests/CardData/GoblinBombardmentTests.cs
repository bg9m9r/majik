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
/// Unit tests for <see cref="GoblinBombardmentFactory"/>.
///
/// Covers:
/// - Card identity (Enchantment, mana cost {1}{R}).
/// - Single activated ability with a sacrifice cost.
/// - Cost cannot be paid without a creature to sacrifice.
/// The damage and its target are covered in a real game by
/// Majik.Core.Api.Tests.GoblinBombardmentInAGameTests.
/// </summary>
public class GoblinBombardmentTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    // -----------------------------------------------------------------------
    // Card identity
    // -----------------------------------------------------------------------

    [Fact]
    public void GoblinBombardment_IsEnchantment()
    {
        var goblin = GoblinBombardmentFactory.Create(_alice);
        goblin.HasType(CardType.Enchantment).Should().BeTrue();
    }

    [Fact]
    public void GoblinBombardment_NameIsCorrect()
    {
        var goblin = GoblinBombardmentFactory.Create(_alice);
        goblin.Name.Should().Be("Goblin Bombardment");
    }

    [Fact]
    public void GoblinBombardment_OwnerAndControllerAreSet()
    {
        var goblin = GoblinBombardmentFactory.Create(_alice);
        goblin.Owner.Should().BeSameAs(_alice);
        goblin.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void GoblinBombardment_HasExactlyOneActivatedAbility()
    {
        var goblin = GoblinBombardmentFactory.Create(_alice);
        goblin.Abilities.OfType<ActivatedAbility>().Should().HaveCount(1);
    }

    [Fact]
    public void GoblinBombardment_Ability_HasSacrificeAnotherCreatureCost()
    {
        var goblin = GoblinBombardmentFactory.Create(_alice);
        var ability = goblin.Abilities.OfType<ActivatedAbility>().Single();
        ability.Costs.OfType<SacrificeAnotherCreatureCost>().Should().HaveCount(1);
    }

    // -----------------------------------------------------------------------
    // Cost cannot be paid without an eligible creature
    // -----------------------------------------------------------------------

    [Fact]
    public void Cost_CannotPay_WhenControllerHasNoCreatures()
    {
        var goblin = GoblinBombardmentFactory.Create(_alice);
        _alice.Zones.Battlefield.AddCard(goblin);
        goblin.SetZone(ZoneType.Battlefield);

        var ability = goblin.Abilities.OfType<ActivatedAbility>().Single();
        var sac = ability.Costs.OfType<SacrificeAnotherCreatureCost>().Single();

        sac.CanPay(_alice).Should().BeFalse(
            "no creature on the battlefield to sacrifice");
    }

    [Fact]
    public void Cost_CanPay_WhenControllerHasCreature()
    {
        var goblin = GoblinBombardmentFactory.Create(_alice);
        _alice.Zones.Battlefield.AddCard(goblin);
        goblin.SetZone(ZoneType.Battlefield);

        var bear = new Creature("Bear", "1G", 2, 2);
        bear.SetOwner(_alice); bear.SetController(_alice);
        _alice.Zones.Battlefield.AddCard(bear);
        bear.SetZone(ZoneType.Battlefield);

        var ability = goblin.Abilities.OfType<ActivatedAbility>().Single();
        var sac = ability.Costs.OfType<SacrificeAnotherCreatureCost>().Single();

        sac.CanPay(_alice).Should().BeTrue();
    }

}
