using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData.Factories;
using Majik.Core.Players;
using Majik.Core.Rules;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// CR 117.1a / 307.5 — "Activate only as a sorcery" gate.
/// <para>
/// Verifies that the <see cref="ActionValidator"/> rejects an
/// <see cref="ActivateAbilityAction"/> whose underlying
/// <see cref="IActivatedAbility.IsSorcerySpeed"/> is true unless the
/// caller signals sorcery-speed timing is available
/// (<see cref="ActivateAbilityAction.SorcerySpeedAvailable"/>: the
/// controller's main phase with an empty stack).
/// </para>
/// <para>
/// The validator is intentionally stateless — these tests model the
/// four timing windows explicitly via the <c>sorcerySpeedAvailable</c>
/// flag, mirroring the cast-side <see cref="CastSpellAction"/> pattern
/// already exercised in <c>ActionValidatorTimingTests</c>.
/// </para>
/// </summary>
public class SorcerySpeedActivationTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    // -------- Walking Ballista {4}: put +1/+1 counter --------
    // The printed ability has no timing restriction (#3961: an earlier JSON
    // marked it sorcery-speed). It is legal whenever its controller has
    // priority (CR 602.2), including outside a sorcery-speed window.

    [Fact]
    public void WalkingBallista_PutCounterAbility_HasNoTimingRestriction()
    {
        var ballista = WalkingBallistaFactory.Create(_alice);
        var putCounter = ballista.Abilities.OfType<IActivatedAbility>()
            .First(a => a.Costs.OfType<Majik.Core.Costs.ManaCostCost>().Any());

        putCounter.IsSorcerySpeed.Should().BeFalse("{4}: Put a +1/+1 counter on Walking Ballista. — no 'Activate only as a sorcery'");
        new ActionValidator().ValidateAction(new ActivateAbilityAction(putCounter, _alice, sorcerySpeedAvailable: false))
            .IsValid.Should().BeTrue("it is activated at instant speed");
    }

    // -------- Wishclaw Talisman {T}, Pay 3 life: tutor + give away ------

    [Fact]
    public void WishclawTalisman_Tutor_LegalAtSorcerySpeed()
    {
        var talisman = WishclawTalismanFactory.Create(_alice);
        var ability = GetActivated(talisman);

        ability.IsSorcerySpeed.Should().BeTrue(
            "Wishclaw Talisman's printed activation is 'Activate only as a sorcery'");

        var result = new ActionValidator().ValidateAction(
            new ActivateAbilityAction(ability, _alice, sorcerySpeedAvailable: true));

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void WishclawTalisman_Tutor_RejectedAtInstantSpeed()
    {
        var talisman = WishclawTalismanFactory.Create(_alice);
        var ability = GetActivated(talisman);

        var result = new ActionValidator().ValidateAction(
            new ActivateAbilityAction(ability, _alice, sorcerySpeedAvailable: false));

        result.IsValid.Should().BeFalse();
        result.Violation!.RuleNumber.Should().Be("307.5");
        result.ErrorMessage.Should().Contain("Wishclaw Talisman");
    }

    // -------- Tasigur, the Golden Fang {B}{G}{U}: opponent picks ------

    [Fact]
    public void Tasigur_GraveyardActivation_LegalAtSorcerySpeed()
    {
        var tasigur = TasigurTheGoldenFangFactory.Create(_alice);
        var ability = GetActivated(tasigur);

        ability.IsSorcerySpeed.Should().BeTrue(
            "Tasigur's {B}{G}{U} activation is 'Activate only as a sorcery'");

        var result = new ActionValidator().ValidateAction(
            new ActivateAbilityAction(ability, _alice, sorcerySpeedAvailable: true));

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Tasigur_GraveyardActivation_RejectedAtInstantSpeed()
    {
        var tasigur = TasigurTheGoldenFangFactory.Create(_alice);
        var ability = GetActivated(tasigur);

        var result = new ActionValidator().ValidateAction(
            new ActivateAbilityAction(ability, _alice, sorcerySpeedAvailable: false));

        result.IsValid.Should().BeFalse();
        result.Violation!.RuleNumber.Should().Be("307.5");
        result.ErrorMessage.Should().Contain("Tasigur");
    }

    // -------- Backward-compat: instant-speed abilities never gate -------

    [Fact]
    public void InstantSpeedAbility_NotGated_RegardlessOfTimingFlag()
    {
        // A vanilla activated ability with sorcerySpeed: false (the
        // default) must remain legal even when the caller signals
        // sorcery-speed isn't available — instant-speed activations
        // bypass the gate entirely.
        var card = new Creature("Stub", "", 1, 1) { Owner = _alice };
        card.SetController(_alice);
        var ability = new ActivatedAbility(source: card, controller: _alice);

        ability.IsSorcerySpeed.Should().BeFalse();

        var result = new ActionValidator().ValidateAction(
            new ActivateAbilityAction(ability, _alice, sorcerySpeedAvailable: false));

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void ActivateAbilityAction_DefaultsToSorcerySpeedAvailable()
    {
        // The single-arg constructor used by the bulk of the existing
        // suite defaults SorcerySpeedAvailable=true so legacy callers
        // don't suddenly fail the new gate. Reaffirmed here so the
        // backward-compat contract is locked in.
        var card = new Creature("Stub2", "", 1, 1) { Owner = _alice };
        card.SetController(_alice);
        var ability = new ActivatedAbility(source: card, controller: _alice, sorcerySpeed: true);
        var action = new ActivateAbilityAction(ability, _alice);

        action.SorcerySpeedAvailable.Should().BeTrue();
        new ActionValidator().ValidateAction(action).IsValid.Should().BeTrue();
    }

    // ----------- helpers -----------

    private static IActivatedAbility GetActivated(ICard card)
    {
        var ability = card.Abilities.OfType<IActivatedAbility>().FirstOrDefault();
        ability.Should().NotBeNull(
            $"{card.Name} should have at least one activated ability");
        return ability!;
    }
}
