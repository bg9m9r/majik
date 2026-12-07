using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.CardData.SpellTemplates.Templates.Bespoke;
using Majik.Core.Effects;
using Majik.Core.Players;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.SpellTemplates.Templates.Bespoke;

public class DeflectingPalmFamilyTemplateTests
{
    private readonly TestGame _game = new(carol: new());
    private SpellBindContext Ctx(string text) =>
        new(new CardEntity { Name = "X", OracleText = text },
            _game.Alice, _ => _, null, null,
            Replacements: _game.Services.Replacements);

    private SpellBindContext CtxWithoutBus(string text) =>
        new(new CardEntity { Name = "X", OracleText = text },
            _game.Alice, _ => _, null, null);

    [Fact]
    public void DeflectingPalm_Binds()
    {
        new DeflectingPalmFamilyTemplate().TryBind(Ctx(
            "The next time a source of your choice would deal damage to you this turn, prevent that damage. " +
            "If damage is prevented this way, Deflecting Palm deals that much damage to that source's controller."))
            .Should().NotBeNull();
    }

    [Fact]
    public void HonorablePassage_Binds()
    {
        new DeflectingPalmFamilyTemplate().TryBind(Ctx(
            "The next time a source of your choice would deal damage to any target this turn, prevent that damage. " +
            "If damage from a red source is prevented this way, Honorable Passage deals that much damage to the source's controller."))
            .Should().NotBeNull();
    }

    [Fact]
    public void InterventionPact_Binds()
    {
        new DeflectingPalmFamilyTemplate().TryBind(Ctx(
            "The next time a source of your choice would deal damage to you this turn, prevent that damage. " +
            "You gain life equal to the damage prevented this way."))
            .Should().NotBeNull();
    }

    [Fact]
    public void ReverseDamage_Binds()
    {
        new DeflectingPalmFamilyTemplate().TryBind(Ctx(
            "The next time a source of your choice would deal damage to you this turn, prevent that damage. " +
            "You gain life equal to the damage prevented this way."))
            .Should().NotBeNull();
    }

    [Fact]
    public void FogOracle_DoesNotMatch()
    {
        new DeflectingPalmFamilyTemplate().TryBind(Ctx(
            "Prevent all combat damage that would be dealt this turn."))
            .Should().BeNull();
    }

    [Fact]
    public void DoesNotBind_WhenReplacementBusUnavailable()
    {
        new DeflectingPalmFamilyTemplate().TryBind(CtxWithoutBus(
            "The next time a source of your choice would deal damage to you this turn, prevent that damage. " +
            "You gain life equal to the damage prevented this way."))
            .Should().BeNull();
    }

    [Fact]
    public void Shield_PreventsDamageToBeneficiaryAndFiresRider()
    {
        var caster = _game.Alice;
        var bus = _game.Services.Replacements;
        var prevented = 0;
        var shield = new PreventNextDamageFromChosenSourceShield(
            caster,
            onPrevent: (amount, _) => prevented = amount);
        bus.Register(shield);

        var result = bus.Apply(new DamageIntent(_game.Bob, 3, TargetPlayer: caster));

        result.Should().BeNull();
        prevented.Should().Be(3);
    }

    [Fact]
    public void Shield_DoesNotApplyToOtherTargets()
    {
        var caster = _game.Alice;
        var other = _game.Bob;
        var bus = _game.Services.Replacements;
        bus.Register(new PreventNextDamageFromChosenSourceShield(caster));

        var result = bus.Apply(new DamageIntent(_game.Carol, 5, TargetPlayer: other));

        result.Should().NotBeNull();
        result!.Amount.Should().Be(5);
    }

    [Fact]
    public void Shield_OneShot_FiresOnlyOnce()
    {
        var caster = _game.Alice;
        var bus = _game.Services.Replacements;
        var fires = 0;
        bus.Register(new PreventNextDamageFromChosenSourceShield(
            caster,
            onPrevent: (_, _) => fires++));

        var first = bus.Apply(new DamageIntent(_game.Bob, 3, TargetPlayer: caster));
        var second = bus.Apply(new DamageIntent(_game.Bob, 4, TargetPlayer: caster));

        first.Should().BeNull();
        second.Should().NotBeNull();
        second!.Amount.Should().Be(4);
        fires.Should().Be(1);
    }
}
