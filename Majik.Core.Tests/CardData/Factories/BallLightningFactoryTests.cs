using System.Linq;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData.Factories;

/// <summary>
/// Unit tests for <see cref="BallLightningFactory"/> (Mirage, {R}{R}{R}).
///
/// Creature — Elemental 6/1. Oracle text:
///   "Trample
///    Haste
///    At the beginning of the end step, sacrifice this creature."
///
/// Covers:
///   - Identity (Elemental 6/1 at {R}{R}{R}, owner / controller).
///   - <see cref="NamedCardFactory"/> dispatch (JSON-backed base shape).
///   - Trample (CR 702.19) + Haste (CR 702.10) keyword markers.
///   - The printed end-step self-sacrifice <see cref="TriggeredAbility"/>
///     is attached structurally on the shape-only path.
///   - On the beginning of the next end step the creature is sacrificed
///     (battlefield → its owner's graveyard).
///   - The trigger fires on ANY player's end step (the printed clause has
///     no possessive), so an opponent's end step also sacrifices it.
/// </summary>
[Trait("Color", "R")]
public class BallLightningFactoryTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void BallLightning_Identity()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Ball Lightning");

        c.Name.Should().Be("Ball Lightning");
        c.ManaCost.Should().Be("{R}{R}{R}");
        c.HasType(CardType.Creature).Should().BeTrue();
        c.HasSubtype(CardSubtype.Elemental).Should().BeTrue();
        c.BasePower.Should().Be(6);
        c.BaseToughness.Should().Be(1);
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }
    [Fact]
    public void BallLightning_HasTrampleAndHaste()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Ball Lightning");

        var keywords = c.Abilities.OfType<KeywordAbility>()
            .Select(k => k.Keyword)
            .ToList();

        keywords.Should().Contain("Trample", "CR 702.19");
        keywords.Should().Contain("Haste", "CR 702.10");
    }

    [Fact]
    public void BallLightning_HasOneEndStepTriggeredAbility()
    {
        var c = (Creature)_game.Game.CreateCard(_alice, "Ball Lightning");

        c.Abilities.OfType<TriggeredAbility>()
            .Should().HaveCount(1, "the printed end-step self-sacrifice trigger");
    }

    [Fact]
    public void EndStepTrigger_OnOwnEndStep_CreatureIsSacrificed()
    {
        var bus = _game.Services.EventBus;
        var zones = _game.Services.Zones;
        var triggers = _game.Services.Triggers;

        var card = (Creature)_game.Game.CreateCard(_alice, "Ball Lightning");

        _game.Place(_alice, card);

        // "At the beginning of the end step, sacrifice this creature."
        var trigger = card.Abilities.OfType<TriggeredAbility>().Single();
        foreach (var e in trigger.Effects) e.Execute();

        // CR 701.16 — sacrificed to its owner's graveyard.
        card.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Battlefield.GetCards().Should().NotContain(card);
        _alice.Zones.Graveyard.GetCards().Should().Contain(card);
    }

    [Fact]
    public void EndStepTrigger_FiresOnAnyPlayersEndStep()
    {
        var card = (Creature)_game.Game.CreateCard(_alice, "Ball Lightning");
        var trigger = card.Abilities.OfType<TriggeredAbility>().Single();

        // The printed clause has no possessive ("the end step"), so the
        // condition matches an End step started by ANY player — CR 603.3a.
        trigger.Condition
            .Matches(new StepStartedEvent(StepStateType.End, _bob), trigger)
            .Should().BeTrue("Ball Lightning sacrifices itself on the next end step regardless of whose turn it is");

        // It does not fire on a non-End step.
        trigger.Condition
            .Matches(new StepStartedEvent(StepStateType.Upkeep, _alice), trigger)
            .Should().BeFalse();
    }

    [Fact]
    public void SelfSac_OnProdPath_PublishesPermanentSacrificedEvent()
    {
        // class-(b) sac-bus pay-down: the routed prod overload threads
        // effects.EventBus into the end-step self-sac closure so the
        // CR 701.16 sacrifice publishes a PermanentSacrificedEvent (CR
        // 701.16a) — the seam aristocrat sacrifice payoffs read. Drives the
        // card EXACTLY as prod does (NamedCardFactory.Create(name, owner,
        // effects) → effects-aware overload).
        var bus = _game.Services.EventBus;
        var effects = _game.Services.Effects;

        var captured = new System.Collections.Generic.List<PermanentSacrificedEvent>();
        bus.Subscribe<PermanentSacrificedEvent>(captured.Add);

        var built = _game.Game.CreateCard(_alice, "Ball Lightning");
        built.Should().BeOfType<Creature>();
        var card = (Creature)built;
        _game.Place(_alice, card);

        var trigger = card.Abilities.OfType<TriggeredAbility>().Single();
        foreach (var e in trigger.Effects) e.Execute();

        captured.Should().ContainSingle(
            "the prod effects-aware dispatch threads the bus so the self-sacrifice "
            + "publishes PermanentSacrificedEvent (CR 701.16a)")
            .Which.SacrificingPlayer.Should().BeSameAs(_alice);
        card.Zone.Should().Be(ZoneType.Graveyard);
        _alice.Zones.Graveyard.GetCards().Should().Contain(card);
    }
}
