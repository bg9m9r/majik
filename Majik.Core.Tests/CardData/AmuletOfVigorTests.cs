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

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Tests for Amulet of Vigor (Worldwake, {1}).
///
/// Covers:
///   - Card identity (name, type, mana cost, owner/controller, one triggered ability).
///   - <see cref="NamedCardFactory"/> dispatch hands back the same shape.
///   - Tapped permanent ETB under controller → Amulet's trigger fires and
///     untaps it (verified end-to-end through ZoneService + ReplacementBus
///     + TriggerManager + Stack).
///   - Untapped permanent ETB under controller → trigger does not fire.
///   - Tapped permanent ETB under opponent → trigger does not fire (oracle
///     "under your control" gate).
///   - Two copies of Amulet of Vigor + one tapped ETB → both triggers
///     queue; resolving both yields a single untap (the second is a no-op
///     because IsTapped is already false at its resolution).
/// </summary>
public class AmuletOfVigorTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void AmuletOfVigor_Identity_ArtifactAt1()
    {
        var amulet = (Artifact)_game.Game.CreateCard(_alice, "Amulet of Vigor");

        amulet.Name.Should().Be("Amulet of Vigor");
        amulet.ManaCost.Should().Be("{1}");
        amulet.HasType(CardType.Artifact).Should().BeTrue();
        amulet.Owner.Should().BeSameAs(_alice);
        amulet.Controller.Should().BeSameAs(_alice);
        amulet.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1);
    }

    [Fact]
    public void AmuletOfVigor_NamedCardFactory_DispatchesShape()
    {
        var card = NamedCardFactory.Create("Amulet of Vigor", _alice);

        card.Should().BeOfType<Artifact>();
        card.Name.Should().Be("Amulet of Vigor");
        card.ManaCost.Should().Be("{1}");
        card.HasType(CardType.Artifact).Should().BeTrue();
        card.Abilities.OfType<TriggeredAbility>().Should().HaveCount(1);
    }

    [Fact]
    public void TappedPermanentEntersUnderController_AmuletUntapsIt()
    {
        var (zones, rep, stack, triggers) = BuildEngine();

        // Amulet of Vigor on the battlefield under Alice's control.
        var amulet = (Artifact)_game.Game.CreateCard(_alice, "Amulet of Vigor");
        _game.Place(_alice, amulet);

        // Boseiju, Who Endures — printed "enters tapped unless you control
        // two or fewer other lands." With three other lands on the
        // battlefield it will enter tapped (CR 614.1c).
        var boseiju = _game.Game.CreateCard(_alice, "Boseiju, Who Endures");
        _game.Place(_alice, boseiju, ZoneType.Hand);
        var entity = new Majik.Core.CardData.CardEntity
        {
            Name = "Boseiju, Who Endures",
            OracleText = "Boseiju, Who Endures enters tapped unless you control two or fewer other lands.",
            TypeLine = "Legendary Land",
        };
        ConditionalEntersTappedBinder.Bind((Land)boseiju, entity, rep).Should().BeTrue();

        // Seed three other lands so Boseiju enters tapped.
        for (int i = 0; i < 3; i++)
        {
            var forest = new Land("Forest", new[] { CardSupertype.Basic }, new[] { CardSubtype.Forest });
            _game.Place(_alice, forest);
        }

        zones.MoveCardTo(boseiju, ZoneType.Battlefield, controller: _alice);

        // ZoneService taps before publishing CardMovedEvent; the trigger
        // condition reads IsTapped=true and queues. CR 614.6.
        ((Permanent)boseiju).IsTapped.Should().BeTrue();
        triggers.PendingCount.Should().Be(1);

        triggers.PutPendingTriggersOnStack(_alice);
        stack.Pop()!.Resolve();

        ((Permanent)boseiju).IsTapped.Should().BeFalse();
    }

    [Fact]
    public void UntappedPermanentEntersUnderController_AmuletDoesNotTrigger()
    {
        var (zones, _, _, triggers) = BuildEngine();

        var amulet = (Artifact)_game.Game.CreateCard(_alice, "Amulet of Vigor");
        _game.Place(_alice, amulet);

        // Grizzly Bears — vanilla creature, enters untapped (no ETB-tapped
        // replacement registered).
        var bear = _game.Game.CreateCard(_alice, "Grizzly Bears");
        _game.Place(_alice, bear, ZoneType.Hand);

        zones.MoveCardTo(bear, ZoneType.Battlefield, controller: _alice);

        ((Permanent)bear).IsTapped.Should().BeFalse();
        triggers.PendingCount.Should().Be(0);
    }

    [Fact]
    public void TappedPermanentEntersUnderOpponent_AmuletDoesNotTrigger()
    {
        var (zones, rep, _, triggers) = BuildEngine();

        // Alice controls Amulet of Vigor.
        var amulet = (Artifact)_game.Game.CreateCard(_alice, "Amulet of Vigor");
        _game.Place(_alice, amulet);

        // Bob casts an unconditional "enters tapped" land — should NOT
        // benefit from Alice's Amulet (oracle: "under YOUR control").
        var bobLand = new Land("Bob's Tap Land");
        _game.Place(_bob, bobLand, ZoneType.Hand);
        rep.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => ReferenceEquals(i.Card, bobLand) && i.ToZone == ZoneType.Battlefield,
            (i, _) => i with { EntersTapped = true }));

        zones.MoveCardTo(bobLand, ZoneType.Battlefield, controller: _bob);

        bobLand.IsTapped.Should().BeTrue();
        triggers.PendingCount.Should().Be(0);
    }

    [Fact]
    public void TwoAmulets_TappedEtb_OnlyOneUntapNeeded_SecondResolutionIsNoOp()
    {
        var (zones, rep, stack, triggers) = BuildEngine();

        // Two Amulets of Vigor on the battlefield.
        var amulet1 = (Artifact)_game.Game.CreateCard(_alice, "Amulet of Vigor");
        _game.Place(_alice, amulet1);

        var amulet2 = (Artifact)_game.Game.CreateCard(_alice, "Amulet of Vigor");
        _game.Place(_alice, amulet2);

        // A creature that enters tapped via a replacement.
        var creature = new Creature("Tapped Bear", "{1}{G}", 2, 2);
        _game.Place(_alice, creature, ZoneType.Hand);
        rep.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => ReferenceEquals(i.Card, creature) && i.ToZone == ZoneType.Battlefield,
            (i, _) => i with { EntersTapped = true }));

        zones.MoveCardTo(creature, ZoneType.Battlefield, controller: _alice);

        // Both Amulets see the same CardMovedEvent — two pending triggers.
        creature.IsTapped.Should().BeTrue();
        triggers.PendingCount.Should().Be(2);

        triggers.PutPendingTriggersOnStack(_alice);

        // Resolve the top (LIFO) — untaps the creature.
        stack.Pop()!.Resolve();
        creature.IsTapped.Should().BeFalse();

        // Resolve the second — the IsTapped guard makes it a no-op. The
        // assertion is twofold: (a) no throw from Permanent.Untap on an
        // already-untapped permanent, and (b) the creature remains
        // untapped.
        Action resolveSecond = () => stack.Pop()!.Resolve();
        resolveSecond.Should().NotThrow();
        creature.IsTapped.Should().BeFalse();
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private (ZoneService zones, ReplacementBus rep, Majik.Core.Stack.Stack stack, TriggerManager triggers) BuildEngine()
    {
        var rep = _game.Services.Replacements;
        var zones = _game.Services.Zones;
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        return (zones, rep, stack, triggers);
    }
}
