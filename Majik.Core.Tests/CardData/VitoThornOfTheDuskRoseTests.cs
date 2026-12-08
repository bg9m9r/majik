using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="VitoThornOfTheDuskRoseFactory"/> (Core Set
/// 2021, {1}{B}{B}).
///
/// Covers:
/// - Identity (name, type Creature, supertype Legendary, subtypes
///   Vampire + Knight, P/T 1/3, mana cost, owner/controller).
/// - NamedCardFactory dispatch.
/// - No printed lifelink; the {3}{B}{B} ability grants it (CR 702.15).
/// - Lifegain trigger (CR 119.3 / 603.6a / 603.7): condition matches
///   controller's strictly-positive deltas only.
/// - Resolution drains "that much" life from the targeted opponent — amount
///   recorded by the trigger condition, or the SetPendingGainAmount hook.
/// - Trigger active only on the battlefield (CR 113.6).
/// </summary>
public class VitoThornOfTheDuskRoseTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    // -----------------------------------------------------------------------
    // Identity
    // -----------------------------------------------------------------------

    [Fact]
    public void Vito_Identity()
    {
        var c = VitoThornOfTheDuskRoseFactory.Create(_alice);

        c.Name.Should().Be("Vito, Thorn of the Dusk Rose");
        c.ManaCost.Should().Be("{2}{B}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSupertype(CardSupertype.Legendary).Should().BeTrue();
        c.HasSubtype(CardSubtype.Vampire).Should().BeTrue();
        c.HasSubtype(CardSubtype.Cleric).Should().BeTrue();
        c.BasePower.Should().Be(1);
        c.BaseToughness.Should().Be(3);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void Vito_DispatchesViaNamedCardFactory()
    {
        var c = NamedCardFactory.Create("Vito, Thorn of the Dusk Rose", _alice);

        c.Should().BeOfType<Creature>();
        c.Name.Should().Be("Vito, Thorn of the Dusk Rose");
        c.HasSupertype(CardSupertype.Legendary).Should().BeTrue();
        c.HasSubtype(CardSubtype.Vampire).Should().BeTrue();
        c.HasSubtype(CardSubtype.Cleric).Should().BeTrue();
    }

    // -----------------------------------------------------------------------
    // No printed lifelink; {3}{B}{B} grants it (CR 702.15)
    // -----------------------------------------------------------------------

    [Fact]
    public void Vito_HasNoLifelinkOfItsOwn()
    {
        var c = VitoThornOfTheDuskRoseFactory.Create(_alice);

        c.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword)
            .Should().NotContain("Lifelink", "Vito's text has no lifelink of its own");
        CombatAbilities.HasLifelink(c).Should().BeFalse();
    }

    [Fact]
    public void Vito_HasTheThreeBBLifelinkGrantAbility_AndTargetOpponentTrigger()
    {
        var c = VitoThornOfTheDuskRoseFactory.Create(_alice);

        var activated = c.Abilities.OfType<ActivatedAbility>().Should().ContainSingle().Subject;
        activated.Costs.OfType<Majik.Core.Costs.ManaCostCost>().Should().ContainSingle()
            .Which.Description.Should().Contain("3").And.Contain("B");

        var trigger = c.Abilities.OfType<TriggeredAbility>().Single();
        trigger.TargetRequests.Should().ContainSingle().Which.Description.Should().Be("target opponent");
    }

    // -----------------------------------------------------------------------
    // Lifegain trigger condition (CR 119.3 / 603.6a)
    // -----------------------------------------------------------------------

    [Fact]
    public void LifegainTrigger_FiresForController_NotOpponent()
    {
        var c = VitoThornOfTheDuskRoseFactory.Create(_alice);
        var trigger = c.Abilities.OfType<TriggeredAbility>().Single();

        trigger.Condition.Matches(new LifeChangedEvent(_alice, 20, 23), trigger).Should().BeTrue();
        trigger.Condition.Matches(new LifeChangedEvent(_bob, 20, 23), trigger).Should().BeFalse();
        trigger.Condition.Matches(new LifeChangedEvent(_alice, 20, 17), trigger).Should().BeFalse();
        trigger.Condition.Matches(new LifeChangedEvent(_alice, 20, 20), trigger).Should().BeFalse();
    }

    // -----------------------------------------------------------------------
    // Drain resolution — "that much"
    // -----------------------------------------------------------------------

    [Fact]
    public void Vito_ControllerGainsThree_TargetedOpponentLosesThree()
    {
        var c = VitoThornOfTheDuskRoseFactory.Create(_alice);

        _alice.Zones.Battlefield.AddCard(c);
        c.SetZone(ZoneType.Battlefield);

        // The trigger is not fired here — stamp via the test hook.
        VitoThornOfTheDuskRoseFactory.SetPendingGainAmount(c, 3);

        var trigger = c.Abilities.OfType<TriggeredAbility>().Single();
        trigger.SetChosenTargets([[_bob]]);
        ResolveWithGame(trigger, _alice, _alice, _bob);

        _bob.LifeTotal.Should().Be(17, "the targeted opponent loses 3 — 'that much'");
    }

    /// <summary>
    /// The routed <see cref="NamedCardFactory.Create(string, Player)"/> build
    /// records the amount as its trigger condition matches.
    /// </summary>
    [Fact]
    public void Vito_DrainsTheTargetedOpponent_OnProdBuild()
    {
        var c = (Creature)NamedCardFactory.Create("Vito, Thorn of the Dusk Rose", _alice);

        _alice.Zones.Battlefield.AddCard(c);
        c.SetZone(ZoneType.Battlefield);

        var trigger = c.Abilities.OfType<TriggeredAbility>().Single();
        trigger.Condition.Matches(new LifeChangedEvent(_alice, 20, 24), trigger).Should().BeTrue();
        trigger.SetChosenTargets([[_bob]]);
        ResolveWithGame(trigger, _alice, _alice, _bob);

        _bob.LifeTotal.Should().Be(16,
            "the prod-built lifegain trigger records the amount (not inert)");
    }

    [Fact]
    public void Vito_NoAmountStamp_DrainNoOps()
    {
        var c = VitoThornOfTheDuskRoseFactory.Create(_alice);

        _alice.Zones.Battlefield.AddCard(c);
        c.SetZone(ZoneType.Battlefield);

        var trigger = c.Abilities.OfType<TriggeredAbility>().Single();

        // No amount stamped — the drain clause must no-op without
        // touching opponent life totals.
        ResolveWithGame(trigger, _alice, _alice, _bob);

        _bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public void Vito_LifegainTrigger_OnlyActiveOnBattlefield()
    {
        var c = VitoThornOfTheDuskRoseFactory.Create(_alice);

        var trigger = c.Abilities.OfType<TriggeredAbility>().Single();
        trigger.ActiveZones.Should().Contain(ZoneType.Battlefield);
        trigger.ActiveZones.Should().NotContain(ZoneType.Graveyard);
    }

    private static void ResolveWithGame(
        TriggeredAbility trigger, Player controller, params Player[] players)
    {
        var game = new GameContext(
            self: controller,
            allPlayers: players,
            activePlayer: controller,
            turnNumber: 1,
            currentPhase: null,
            stack: new Majik.Core.Stack.Stack(new EventBus()));

        trigger.ResolveAsync(agent: null, game: game).AsTask().GetAwaiter().GetResult();
    }
}
