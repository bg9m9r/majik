using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 702.62 — suspend in real games, with deck-built cards: the card is
/// suspended from hand through its "Suspend" cast option (a special action,
/// CR 116.2f), a time counter is removed at each of its owner's upkeeps, and
/// when the last is removed the card is cast without paying its mana cost.
/// </summary>
public sealed partial class FactorySpellsInAGameTests
{
    [Fact]
    public async Task RiftBolt_Suspended_IsExiledWithOneTimeCounter_AndNotCastYet()
    {
        var alice = new Seat { Hand = ["Rift Bolt"], Lands = Lands(CardSubtype.Mountain, 1) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bolt = (Card)t.Find(t.Alice, "Rift Bolt", ZoneType.Hand)!;
        CastOptionDto? offered = null;
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.LegalActions?.CastOptions?.FirstOrDefault(o => o.Kind == "Suspend") is { } o)
                offered ??= o;
        };

        // Turn 1 Alice suspends it; turn 2 is Bob's.
        await Play(t, alice, bob, 2, 0,
            // Expected = false: the harness does not require a cast (suspending is not one).
            new Step(true, "Rift Bolt", () => true) { OptionKind = "Suspend", Expected = false });

        offered!.ManaCost.Should().Be("{R}", "Suspend 1—{R} costs {R}");
        offered.Label.Should().Be("Suspend Rift Bolt for {R} (1 time counter)");
        bolt.Zone.Should().Be(ZoneType.Exile);
        bolt.SuspendTimeCounters.Should().Be(1, "it is exiled with its one time counter (CR 702.62a)");
        t.Cast.Should().NotContain("Rift Bolt", "suspending a card is not casting it (CR 116.2f)");
        t.Bob.LifeTotal.Should().Be(20);

        var exiled = t.Facade.GetState().Players.Single(p => p.Id == t.Alice.Id).Exile.Cards
            .Single(c => c.InstanceId == bolt.InstanceId);
        exiled.Counters.Should().Contain("Time", 1, "a suspended card shows its time counters (CR 702.62b)");
    }

    [Fact]
    public async Task RiftBolt_Suspended_IsCastAtAlicesNextUpkeep_AndDealsThree()
    {
        var alice = new Seat { Hand = ["Rift Bolt"], Lands = Lands(CardSubtype.Mountain, 1) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bolt = (Card)t.Find(t.Alice, "Rift Bolt", ZoneType.Hand)!;

        // Suspended on turn 1; its last time counter is removed at Alice's
        // turn-3 upkeep and it is cast for free, aimed at Bob.
        await Play(t, alice, bob, 3, 0,
            new Step(true, "Rift Bolt", () => true) { OptionKind = "Suspend", Targets = ["Bob"] });

        t.Cast.Should().Contain("Rift Bolt");
        t.Bob.LifeTotal.Should().Be(17, "Rift Bolt deals 3 damage to any target");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        bolt.SuspendTimeCounters.Should().BeNull();
    }

    [Fact]
    public async Task RiftBolt_SuspendIsNotOffered_WithoutTheMana()
    {
        var alice = new Seat { Hand = ["Rift Bolt"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var offered = false;
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.LegalActions?.CastOptions?.Any(o => o.Kind == "Suspend") == true) offered = true;
        };

        await Play(t, alice, bob, 2, 0);

        offered.Should().BeFalse("its suspend cost {R} cannot be paid with no land");
    }

    [Fact]
    public async Task LivingEnd_Suspended_ReturnsTheGraveyardCreatures_WhenItIsCast()
    {
        var alice = new Seat { Hand = ["Living End"], Graveyard = ["Grizzly Bears"], Lands = Lands(CardSubtype.Swamp, 4) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var livingEnd = (Card)t.Find(t.Alice, "Living End", ZoneType.Hand)!;

        // Suspend 3—{2}{B}{B} on turn 1; counters removed on turns 3, 5 and 7.
        await Play(t, alice, bob, 7, 0,
            new Step(true, "Living End", () => true) { OptionKind = "Suspend" });

        t.Cast.Should().Contain("Living End");
        livingEnd.Zone.Should().Be(ZoneType.Graveyard);
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull(
            "Living End returns the creature cards it exiled from Alice's graveyard");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().BeNull("Bob's creature is sacrificed");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
    }

    [Fact]
    public async Task LivingEnd_IsNotCast_BeforeItsLastTimeCounterIsRemoved()
    {
        var alice = new Seat { Hand = ["Living End"], Graveyard = ["Grizzly Bears"], Lands = Lands(CardSubtype.Swamp, 4) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var livingEnd = (Card)t.Find(t.Alice, "Living End", ZoneType.Hand)!;

        await Play(t, alice, bob, 6, 0,
            new Step(true, "Living End", () => true) { OptionKind = "Suspend", Expected = false });

        t.Cast.Should().NotContain("Living End");
        livingEnd.Zone.Should().Be(ZoneType.Exile);
        livingEnd.SuspendTimeCounters.Should().Be(1, "two of its three time counters were removed (turns 3 and 5)");
    }

    [Fact]
    public async Task LotusBloom_SuspendedForNothing_EntersTheBattlefield()
    {
        var alice = new Seat { Hand = ["Lotus Bloom"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        // Suspend 3—{0}: no mana is needed to suspend it.
        await Play(t, alice, bob, 7, 0,
            new Step(true, "Lotus Bloom", () => true) { OptionKind = "Suspend" });

        t.Cast.Should().Contain("Lotus Bloom");
        t.Find(t.Alice, "Lotus Bloom", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    public async Task CrashingFootfalls_Suspended_MakesTwoRhinos()
    {
        var alice = new Seat { Hand = ["Crashing Footfalls"], Lands = Lands(CardSubtype.Forest, 1) };
        var bob = new Seat();
        var t = Build(alice, bob);

        // Suspend 4—{G}: counters removed on turns 3, 5, 7 and 9.
        await Play(t, alice, bob, 9, 0,
            new Step(true, "Crashing Footfalls", () => true) { OptionKind = "Suspend" });

        t.Cast.Should().Contain("Crashing Footfalls");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.HasType(CardType.Creature) && c.Name.Contains("Rhino"))
            .Should().Be(2, "Crashing Footfalls creates two 4/4 Rhino tokens with trample");
    }

    [Fact]
    public async Task KeldonHalberdier_CastFromSuspend_HasHaste_AndAttacksThatTurn()
    {
        var alice = new Seat { Hand = ["Keldon Halberdier"], Lands = Lands(CardSubtype.Mountain, 1), Attackers = ["Keldon Halberdier"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var halberdier = (Card)t.Find(t.Alice, "Keldon Halberdier", ZoneType.Hand)!;

        // Suspend 4—{R}: suspended turn 1; counters removed on turns 3, 5, 7
        // and 9. Cast at the turn-9 upkeep, it attacks that turn.
        await Play(t, alice, bob, 9, 0,
            new Step(true, "Keldon Halberdier", () => true) { OptionKind = "Suspend" });

        t.Cast.Should().Contain("Keldon Halberdier");
        halberdier.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.LifeTotal.Should().Be(16, "CR 702.62a — a creature cast from suspend has haste, so the 4/1 attacks the turn it is cast");
    }

    [Fact]
    public async Task RiftBolt_LastTimeCounterRemoved_TheCastIsOptional_AndDecliningLeavesItExiled()
    {
        var alice = new Seat { Hand = ["Rift Bolt"], Lands = Lands(CardSubtype.Mountain, 1), No = ["Rift Bolt"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bolt = (Card)t.Find(t.Alice, "Rift Bolt", ZoneType.Hand)!;

        await Play(t, alice, bob, 3, 0,
            new Step(true, "Rift Bolt", () => true) { OptionKind = "Suspend", Expected = false });

        t.Prompts.Should().Contain(p => p.StartsWith("A:ChoiceCommand"), "the cast is a \"you may\" (CR 702.62a)");
        t.Cast.Should().NotContain("Rift Bolt", "Alice declined");
        bolt.Zone.Should().Be(ZoneType.Exile, "if you don't cast it, it remains exiled (CR 702.62a)");
        bolt.IsSuspended.Should().BeFalse("it has no time counters left");
        t.Bob.LifeTotal.Should().Be(20);
    }
}