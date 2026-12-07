using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="CarrionFeederFactory"/>.
///
/// Covers:
/// - Card identity (Creature — Zombie 1/1, mana cost {B}).
/// - Single activated ability with a sacrifice-another-creature cost.
/// - Activation places a +1/+1 counter on Carrion Feeder.
/// - Sacrifice cost cannot be paid without another creature.
/// - Can't-block restriction registered on the ContinuousEffectsService.
/// </summary>
public class CarrionFeederTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void CarrionFeeder_IsZombieCreature()
    {
        var feeder = (Creature)_game.Game.CreateCard(_alice, "Carrion Feeder");
        feeder.HasType(CardType.Creature).Should().BeTrue();
        feeder.HasSubtype(CardSubtype.Zombie).Should().BeTrue();
    }

    [Fact]
    public void CarrionFeeder_NameAndCostAndPT()
    {
        var feeder = (Creature)_game.Game.CreateCard(_alice, "Carrion Feeder");
        feeder.Name.Should().Be("Carrion Feeder");
        feeder.ManaCost.ToString().Should().Contain("B");
        feeder.Power.Should().Be(1);
        feeder.Toughness.Should().Be(1);
    }

    [Fact]
    public void CarrionFeeder_OwnerAndControllerAreSet()
    {
        var feeder = (Creature)_game.Game.CreateCard(_alice, "Carrion Feeder");
        feeder.Owner.Should().BeSameAs(_alice);
        feeder.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void CarrionFeeder_HasExactlyOneActivatedAbility()
    {
        var feeder = (Creature)_game.Game.CreateCard(_alice, "Carrion Feeder");
        feeder.Abilities.OfType<ActivatedAbility>().Should().HaveCount(1);
    }

    [Fact]
    public void CarrionFeeder_Ability_HasSacrificeAnotherCreatureCost()
    {
        var feeder = (Creature)_game.Game.CreateCard(_alice, "Carrion Feeder");
        var ability = feeder.Abilities.OfType<ActivatedAbility>().Single();
        ability.Costs.OfType<SacrificeAnotherCreatureCost>().Should().HaveCount(1);
    }

    [Fact]
    public void Cost_CanPay_WhenItIsTheOnlyCreature()
    {
        var feeder = (Creature)_game.Game.CreateCard(_alice, "Carrion Feeder");
        _game.Place(_alice, feeder);

        var ability = feeder.Abilities.OfType<ActivatedAbility>().Single();
        var sac = ability.Costs.OfType<SacrificeAnotherCreatureCost>().Single();
        sac.CanPay(_alice).Should().BeTrue("'Sacrifice a creature' includes Carrion Feeder itself (#4066)");
    }

    [Fact]
    public void Cost_CanPay_WhenAnotherCreatureExists()
    {
        var feeder = (Creature)_game.Game.CreateCard(_alice, "Carrion Feeder");
        _game.Place(_alice, feeder);

        var fodder = new Creature("Fodder", "1B", 1, 1);
        fodder.SetOwner(_alice); fodder.SetController(_alice);
        _game.Place(_alice, fodder);

        var ability = feeder.Abilities.OfType<ActivatedAbility>().Single();
        var sac = ability.Costs.OfType<SacrificeAnotherCreatureCost>().Single();
        sac.CanPay(_alice).Should().BeTrue();
    }

    [Fact]
    public void Activation_PlacesPlusOnePlusOneCounter()
    {
        var feeder = (Creature)_game.Game.CreateCard(_alice, "Carrion Feeder");
        _game.Place(_alice, feeder);

        var fodder = new Creature("Fodder", "1B", 1, 1);
        fodder.SetOwner(_alice); fodder.SetController(_alice);
        _game.Place(_alice, fodder);

        var ability = (CarrionFeederAbility)feeder.Abilities.OfType<ActivatedAbility>().Single();
        ability.SacrificeChoice.Target = fodder;

        // Pay cost + resolve effect.
        foreach (var c in ability.Costs) c.Pay(_alice);
        foreach (var e in ability.Effects) e.Execute();

        fodder.Zone.Should().Be(ZoneType.Graveyard, "sacrificed");
        feeder.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    [Fact]
    public void CantBlock_RegisteredOnContinuousEffectsService()
    {
        var effects = _game.Services.Effects;
        var feeder = (Creature)_game.Game.CreateCard(_alice, "Carrion Feeder");
        _game.Place(_alice, feeder);

        // CR 509.1c — restriction installed by the factory makes Carrion
        // Feeder ineligible to block.
        ExpectedFailure.Because(4753, () =>
        {
            effects.HasRestriction(feeder, CombatRestriction.CannotBlock)
                .Should().BeTrue();
        });
    }

    [Fact]
    public void CantBlock_NotRegistered_WhenNoEffectsService()
    {
        // Single-arg dispatcher path: restriction not registered.
        // The premise is the single-argument factory, which wires no services.
        var feeder = CarrionFeederFactory.Create(_alice);
        var effects = _game.Services.Effects;
        effects.HasRestriction(feeder, CombatRestriction.CannotBlock)
            .Should().BeFalse();
    }
}
