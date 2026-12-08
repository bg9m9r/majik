using System.Linq;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Abilities;

/// <summary>
/// CR 602.5c / 605.1a — general "Activate only if &lt;condition&gt;"
/// activation restriction on an ordinary activated ability. Distinct from
/// the timing-only <see cref="IActivatedAbility.IsSorcerySpeed"/> rider:
/// this gates on an arbitrary game-state predicate (Mox Opal Metalcraft,
/// Shifting Woodland's Delirium, Nettle Sentinel's untap condition, …).
/// </summary>
public class ActivatedAbilityConditionGateTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    private ActivatedAbility GatedAbility(Func<bool> gate)
    {
        var land = new Land("Gated Land");
        land.SetOwner(_alice);
        land.SetController(_alice);
        _game.Place(_alice, land);
        return new ActivatedAbility(
            source: land,
            controller: _alice,
            canActivateCheck: gate);
    }

    [Fact]
    public void NoGate_DefaultsToActivatable()
    {
        var ab = new ActivatedAbility(source: new Land("L"), controller: _alice);
        ab.CanActivateNow().Should().BeTrue();
    }

    [Fact]
    public void Gate_True_Activatable()
    {
        var ab = GatedAbility(() => true);
        ab.CanActivateNow().Should().BeTrue();
    }

    [Fact]
    public void Gate_False_NotActivatable()
    {
        var ab = GatedAbility(() => false);
        ab.CanActivateNow().Should().BeFalse();
    }

    [Fact]
    public void Validator_RejectsActivation_WhenGateFalse()
    {
        var ab = GatedAbility(() => false);
        var action = new ActivateAbilityAction(ab, _alice);
        var r = new ActionValidator().ValidateAction(action);
        r.IsValid.Should().BeFalse();
        r.ErrorMessage.Should().Contain("Activate only");
    }

    [Fact]
    public void Validator_AllowsActivation_WhenGateTrue()
    {
        var ab = GatedAbility(() => true);
        var action = new ActivateAbilityAction(ab, _alice);
        new ActionValidator().ValidateAction(action).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Activator_ThrowsActivation_WhenGateFalse()
    {
        var stack = _game.Services.Stack;
        var activator = new AbilityActivator(stack);
        var ab = GatedAbility(() => false);

        activator.CanActivate(ab, _alice).Should().BeFalse();
    }

    [Fact]
    public void Gate_ReevaluatedOnEachCall()
    {
        var flag = false;
        var ab = GatedAbility(() => flag);
        ab.CanActivateNow().Should().BeFalse();
        flag = true;
        ab.CanActivateNow().Should().BeTrue();
    }

    // ── Context-aware gate (Task 3.1) ──────────────────────────────────────

    [Fact]
    public void CtxGate_Preferred_WhenContextSupplied()
    {
        // The context-aware gate reads the supplied game; here it returns true
        // iff there are any opponents.
        var bob = _game.Bob;
        var ab = new ActivatedAbility(
            source: new Land("L"),
            controller: _alice,
            canActivateCheck: () => false, // context-less would say false
            canActivateCheckCtx: g => g.Opponents.Count > 0);

        ab.CanActivateNow(_game.Context()).Should().BeTrue();
    }

    [Fact]
    public void CtxGate_FallsBackToContextlessGate_WhenNoContext()
    {
        // No GameContext available → the context-aware gate is skipped and the
        // context-less Func<bool> fallback decides.
        var ab = new ActivatedAbility(
            source: new Land("L"),
            controller: _alice,
            canActivateCheck: () => true,
            canActivateCheckCtx: _ => false);

        ab.CanActivateNow((Majik.Core.Game.GameContext?)null).Should().BeTrue();
        ab.CanActivateNow().Should().BeTrue();
    }

    [Fact]
    public void CtxGate_ReadsLiveState()
    {
        var bob = _game.Bob;
        var ab = new ActivatedAbility(
            source: new Land("L"),
            controller: _alice,
            canActivateCheckCtx: g => g.Opponents.Any(o => o.LifeLostThisTurn > 0));

        ab.CanActivateNow(_game.Context()).Should().BeFalse();
        bob.LoseLife(2);
        ab.CanActivateNow(_game.Context()).Should().BeTrue();
    }

    [Fact]
    public void CtxGate_MirroredOntoStackCopy_ByActivator()
    {
        var bob = _game.Bob;
        bob.LoseLife(1);
        var stack = _game.Services.Stack;
        var activator = new AbilityActivator(stack);
        var ab = new ActivatedAbility(
            source: new Land("L"),
            controller: _alice,
            canActivateCheckCtx: g => g.Opponents.Any(o => o.LifeLostThisTurn > 0));

        activator.CanActivate(ab, _alice, _game.Context()).Should().BeTrue();
    }
}
