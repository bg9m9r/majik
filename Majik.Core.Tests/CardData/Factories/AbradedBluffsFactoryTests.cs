using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="AbradedBluffsFactory"/> (Outlaws of Thunder
/// Junction "painland Desert" cycle).
///
/// R/W damage-dealing tapland. Oracle text (verified against Scryfall):
///   "This land enters tapped.
///    When this land enters, it deals 1 damage to target opponent.
///    {T}: Add {R} or {W}."
///
/// Type line is <c>Land — Desert</c>. Identity + dual mana load from the
/// embedded JSON definition via
/// <see cref="Majik.Core.CardData.Definitions.CardDefinitionFactory"/>; the
/// ETB damage trigger is wired in code (Sunscorched Desert pattern,
/// restricted to a player target).
///
/// Covers:
/// - Identity (Land, Desert subtype, nonbasic, owner/controller).
/// - Two single-colour mana abilities — {R} and {W} (CR 605.1a).
/// - ETB triggered ability (CR 603.6a) — 1 damage to the chosen opponent.
/// - Enters-tapped (CR 614.1c) — present when wired through a
///   <see cref="ReplacementBus"/>; absent on the shape-only path.
/// - Fizzle (CR 608.2b) — no target chosen → clean no-op.
/// - <see cref="NamedCardFactory"/> dispatch.
/// </summary>
[Trait("Color", "C")]
public class AbradedBluffsFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void AbradedBluffs_Identity_LandWithDesertSubtype()
    {
        var land = (Land)_game.Place(_alice, "Abraded Bluffs");

        land.Name.Should().Be("Abraded Bluffs");
        land.HasType(CardType.Land).Should().BeTrue();
        land.HasSubtype(CardSubtype.Desert).Should().BeTrue(
            "Abraded Bluffs' printed type line is 'Land — Desert'");
        land.HasSupertype(CardSupertype.Basic).Should().BeFalse(
            "Abraded Bluffs is a nonbasic Land");
        land.Owner.Should().BeSameAs(_alice);
        land.Controller.Should().BeSameAs(_alice);

        land.Abilities.OfType<ManaAbility>().Should().HaveCount(2);
        land.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1);
    }
    // -----------------------------------------------------------------------
    // {T}: Add {R} or {W}
    // -----------------------------------------------------------------------

    [Fact]
    public void AbradedBluffs_HasManaAbility_ForRed()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Abraded Bluffs");

        land.Abilities.OfType<ManaAbility>()
            .Should().ContainSingle(m => m.ManaGenerated.Red == 1 && m.ManaGenerated.White == 0);
    }

    [Fact]
    public void AbradedBluffs_HasManaAbility_ForWhite()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Abraded Bluffs");

        land.Abilities.OfType<ManaAbility>()
            .Should().ContainSingle(m => m.ManaGenerated.White == 1 && m.ManaGenerated.Red == 0);
    }

    // -----------------------------------------------------------------------
    // Enters-tapped (CR 614.1c)
    // -----------------------------------------------------------------------

    /// <summary>
    /// CR 614.1c — "This land enters tapped." When the
    /// EntersTappedReplacement is registered on the ReplacementBus, the
    /// ZoneService.MoveCardTo path sets IsTapped on landing. (Production
    /// load wires this from the oracle text via EntersTappedBinder; the
    /// test registers it directly to exercise the tapped landing.)
    /// </summary>
    [Fact]
    public void AbradedBluffs_EntersTapped_WhenReplacementRegistered()
    {
        var (zones, _, triggers, rep) = BuildEngine();

        var land = (Land)_game.Game.CreateCard(_alice, "Abraded Bluffs");
        rep.Register(new EntersTappedReplacement(land));
        _game.Place(_alice, land, ZoneType.Hand);
        triggers.BindCard(land);

        zones.MoveCardTo(land, ZoneType.Battlefield, controller: _alice);

        land.IsTapped.Should().BeTrue("CR 614.1c — Abraded Bluffs enters tapped");
        land.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public void AbradedBluffs_EntersUntapped_OnShapeOnlyPath()
    {
        var bus = _game.Services.EventBus;
        var zones = _game.Services.Zones;

        var land = AbradedBluffsFactory.Create(_alice);
        _game.Place(_alice, land, ZoneType.Hand);

        zones.MoveCardTo(land, ZoneType.Battlefield, controller: _alice);

        land.IsTapped.Should().BeFalse(
            "shape-only path omits the enters-tapped replacement");
    }

    // -----------------------------------------------------------------------
    // ETB trigger — 1 damage to target opponent (CR 603.6a)
    // -----------------------------------------------------------------------

    [Fact]
    public void AbradedBluffs_EtbTrigger_IsBattlefieldActive()
    {
        var land = (Land)_game.Game.CreateCard(_alice, "Abraded Bluffs");
        var trigger = land.Abilities.OfType<TriggeredAbility>().Single();

        trigger.ActiveZones.Should().Contain(ZoneType.Battlefield);
    }

    /// <summary>
    /// CR 603.6a — "When this land enters, it deals 1 damage to target
    /// opponent." With the opponent chosen as the target, the chosen
    /// player loses 1 life on resolution (Player → Player.LoseLife via
    /// Fx.DealDamageAny).
    /// </summary>
    [Fact]
    public void AbradedBluffs_EntersBattlefield_OnePointToTargetOpponent()
    {
        var (zones, stack, triggers, _) = BuildEngine();

        var land = (Land)_game.Game.CreateCard(_alice, "Abraded Bluffs");
        _game.Place(_alice, land, ZoneType.Hand);
        triggers.BindCard(land);

        var bobLifeBefore = _bob.LifeTotal;

        zones.MoveCardTo(land, ZoneType.Battlefield, controller: _alice);

        triggers.PendingCount.Should().Be(1,
            "ETB damage trigger must queue on entering battlefield");

        var etbTrigger = land.Abilities.OfType<TriggeredAbility>().Single();
        etbTrigger.SetChosenTargets(new[]
        {
            (IReadOnlyList<object>)new object[] { _bob },
        });

        triggers.PutPendingTriggersOnStack(_alice);
        stack.Pop()!.Resolve();

        _bob.LifeTotal.Should().Be(bobLifeBefore - AbradedBluffsFactory.DamageAmount,
            "target opponent should lose 1 life on Abraded Bluffs' ETB");
    }

    /// <summary>
    /// CR 608.2b — when no target was chosen, the damage effect is a clean
    /// no-op. No life total changes.
    /// </summary>
    [Fact]
    public void AbradedBluffs_NoTargetChosen_DamageNoOps()
    {
        var (zones, stack, triggers, _) = BuildEngine();

        var land = (Land)_game.Game.CreateCard(_alice, "Abraded Bluffs");
        _game.Place(_alice, land, ZoneType.Hand);
        triggers.BindCard(land);

        var aliceLifeBefore = _alice.LifeTotal;
        var bobLifeBefore = _bob.LifeTotal;

        zones.MoveCardTo(land, ZoneType.Battlefield, controller: _alice);

        triggers.PutPendingTriggersOnStack(_alice);
        if (!stack.IsEmpty)
        {
            stack.Pop()!.Resolve();
        }

        _alice.LifeTotal.Should().Be(aliceLifeBefore,
            "fizzle (no target) must not change any life total");
        _bob.LifeTotal.Should().Be(bobLifeBefore);
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private (ZoneService zones, Majik.Core.Stack.Stack stack, TriggerManager triggers, ReplacementBus replacements) BuildEngine()
    {
        var bus = _game.Services.EventBus;
        var rep = _game.Services.Replacements;
        var zones = _game.Services.Zones;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        return (zones, stack, triggers, rep);
    }
}
