using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="EarthshakerKhenraFactory"/>.
///
/// Covers:
/// - Card identity (name, Creature type, subtypes, P/T, owner/controller).
/// - Ability set: a Haste KeywordAbility marker + a single ETB TriggeredAbility
///   with a 1..1 TargetRequest.
/// - ETB resolution: a CannotBlock CombatRestrictionEffect is registered on the
///   chosen target's ContinuousEffectsService when the target's power ≤ 2.
/// - ETB resolution gates: power-too-high (>2) leaves no restriction; null
///   ActiveEffects on the target is a no-op.
/// - NamedCardFactory dispatch returns an EarthshakerKhenra instance.
/// </summary>
public class EarthshakerKhenraTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    // -----------------------------------------------------------------------
    // Card identity
    // -----------------------------------------------------------------------

    [Fact]
    public void EarthshakerKhenra_NameIsCorrect()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");

        k.Name.Should().Be("Earthshaker Khenra");
    }

    [Fact]
    public void EarthshakerKhenra_IsCreature()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");

        k.HasType(CardType.Creature).Should().BeTrue();
    }

    [Fact]
    public void EarthshakerKhenra_HasCorrectSubtypes()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");

        k.HasSubtype(CardSubtype.Jackal).Should().BeTrue("printed type is Jackal Warrior");
        k.HasSubtype(CardSubtype.Warrior).Should().BeTrue();
    }

    [Fact]
    public void EarthshakerKhenra_HasCorrectStats()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");

        k.BasePower.Should().Be(2);
        k.BaseToughness.Should().Be(1);
    }

    [Fact]
    public void EarthshakerKhenra_OwnerAndControllerAreSet()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");

        k.Owner.Should().BeSameAs(_alice);
        k.Controller.Should().BeSameAs(_alice);
    }

    // -----------------------------------------------------------------------
    // Ability set
    // -----------------------------------------------------------------------

    [Fact]
    public void EarthshakerKhenra_HasHasteKeyword()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");

        k.Abilities.OfType<KeywordAbility>()
            .Should().ContainSingle(a => a.Keyword == "Haste",
                "Earthshaker Khenra has Haste (CR 702.10)");
    }

    [Fact]
    public void EarthshakerKhenra_HasExactlyOneTriggeredAbility()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");

        k.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1,
            "the ETB target-can't-block trigger is the only triggered ability");
    }

    [Fact]
    public void EarthshakerKhenra_EtbTriggerDeclaresOneTargetRequest()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");

        var etb = k.Abilities.OfType<TriggeredAbility>().First();
        etb.TargetRequests.Should().HaveCount(1, "the ETB targets one creature");
        etb.TargetRequests[0].MinTargets.Should().Be(1);
        etb.TargetRequests[0].MaxTargets.Should().Be(1);
    }

    // -----------------------------------------------------------------------
    // ETB resolution — CannotBlock restriction registration
    // -----------------------------------------------------------------------

    [Fact]
    public void EarthshakerKhenra_EtbEffect_RegistersCannotBlockOnLegalTarget()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");
        var bob = _game.Bob;

        var target = new Creature("Bear", "1G", 2, 2);
        target.SetOwner(bob);
        target.SetController(bob);
        _game.Place(bob, target);
        var service = _game.Services.Effects;
        target.ActiveEffects = service;

        var etb = k.Abilities.OfType<TriggeredAbility>().First();
        etb.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { target },
        });

        foreach (var effect in etb.Effects) effect.Execute();

        service.HasRestriction(target, CombatRestriction.CannotBlock).Should().BeTrue(
            "the ETB rider locks the chosen creature out of blocking this turn");
    }

    [Fact]
    public void EarthshakerKhenra_EtbEffect_NoRestriction_WhenTargetPowerExceedsThreshold()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");
        var bob = _game.Bob;

        // 3-power target — power exceeds the printed "2 or less" gate.
        var target = new Creature("Hill Giant", "3R", 3, 3);
        target.SetOwner(bob);
        target.SetController(bob);
        _game.Place(bob, target);
        var service = _game.Services.Effects;
        target.ActiveEffects = service;

        var etb = k.Abilities.OfType<TriggeredAbility>().First();
        etb.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { target },
        });

        foreach (var effect in etb.Effects) effect.Execute();

        service.HasRestriction(target, CombatRestriction.CannotBlock).Should().BeFalse(
            "power-3 creature fails the resolution-time 'power 2 or less' recheck (CR 608.2b)");
    }

    [Fact]
    public void EarthshakerKhenra_EtbEffect_NoActiveEffects_DoesNotThrow()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");
        var bob = _game.Bob;

        // Target with no ContinuousEffectsService wired — shape-only.
        var target = new Creature("Bear", "1G", 2, 2);
        target.SetOwner(bob);
        target.SetController(bob);
        _game.Place(bob, target);
        target.ActiveEffects = null;

        var etb = k.Abilities.OfType<TriggeredAbility>().First();
        etb.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { target },
        });

        var act = () => { foreach (var effect in etb.Effects) effect.Execute(); };

        act.Should().NotThrow("the effect body guards on a null ActiveEffects");
    }

    [Fact]
    public void EarthshakerKhenra_EtbEffect_NoRestriction_WhenTargetLeftBattlefield()
    {
        var k = (Creature)_game.Game.CreateCard(_alice, "Earthshaker Khenra");
        var bob = _game.Bob;

        // Target was put in graveyard between target-pick and resolution —
        // CR 608.2b illegal-target check fails.
        var target = new Creature("Bear", "1G", 2, 2);
        target.SetOwner(bob);
        target.SetController(bob);
        _game.Place(bob, target, ZoneType.Graveyard);
        var service = _game.Services.Effects;
        target.ActiveEffects = service;

        var etb = k.Abilities.OfType<TriggeredAbility>().First();
        etb.SetChosenTargets(new IReadOnlyList<object>[]
        {
            new object[] { target },
        });

        foreach (var effect in etb.Effects) effect.Execute();

        service.HasRestriction(target, CombatRestriction.CannotBlock).Should().BeFalse(
            "target left the battlefield between cast and resolution — CR 608.2b");
    }

    // -----------------------------------------------------------------------
    // NamedCardFactory dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void NamedCardFactory_DispatchesEarthshakerKhenra()
    {
        var card = Majik.Core.CardData.NamedCardFactory.Create("Earthshaker Khenra", _alice);

        card.Should().BeOfType<Creature>("Earthshaker Khenra is a Creature");
        card.Name.Should().Be("Earthshaker Khenra");
        card.Abilities.OfType<KeywordAbility>()
            .Should().Contain(a => a.Keyword == "Haste",
                "the dispatcher returns a fully-wired card with Haste");
        card.Abilities.OfType<TriggeredAbility>()
            .Should().HaveCount(1, "the dispatcher attaches the ETB trigger");
    }
}
