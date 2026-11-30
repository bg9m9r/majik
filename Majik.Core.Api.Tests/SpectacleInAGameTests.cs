using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 702.118 spectacle, chosen at cast (CR 601.2b) through the priority
/// prompt's cast options, in a real game with deck-built cards. Spectacle is
/// offered only while an opponent of the caster has lost life this turn
/// (CR 702.118a).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    // Skewer the Critics, printed lines: "Spectacle {R}" and
    // "Skewer the Critics deals 3 damage to any target."
    [Fact]
    [Validates("Skewer the Critics", 1)]
    [Validates("Skewer the Critics", 2)]
    [Majik.Core.Api.Tests.DeckValidation.ProvesKeywordMechanism("cast option", "Skewer the Critics", "Spectacle")]
    public async Task SkewerTheCritics_AfterBobLostLife_IsCastForItsSpectacleCost()
    {
        var alice = new Seat { Hand = ["Lightning Bolt", "Skewer the Critics"], Lands = Lands(CardSubtype.Mountain, 2), AutoPay = true };
        var bob = new Seat();
        var t = Build(alice, bob);
        var watch = new CostWatch(t, "Skewer the Critics", "Spectacle");
        t.Observe = watch.Observe;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Lightning Bolt", () => true) { Targets = ["Bob"] },
            new Step(true, "Skewer the Critics", () => t.Bob.LifeTotal < 20) { OptionKind = "Spectacle", Targets = ["Bob"] });

        watch.Option!.ManaCost.Should().Be("{R}", "the spectacle cost is {R}");
        watch.Totals.Should().Equal(["{R}"], "the mana prompt asks the spectacle cost");
        LandsTapped(t.Alice).Should().Be(2, "{R} for Lightning Bolt and {R} for Skewer the Critics");
        t.Bob.LifeTotal.Should().Be(14, "Bolt deals 3, then Skewer the Critics deals 3");
        t.Find(t.Alice, "Skewer the Critics", ZoneType.Graveyard).Should().NotBeNull();
    }

    [Fact]
    [Validates("Skewer the Critics", 1)]
    public async Task SkewerTheCritics_SpectacleIsNotOffered_BeforeAnOpponentLosesLife()
    {
        var alice = new Seat { Hand = ["Skewer the Critics"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var offered = false;
        t.Observe = p => offered |= p.PlayerId == t.Alice.Id && p.LegalActions?.CastOptions?.Any(o => o.Kind == "Spectacle") == true;
        var spectacle = new Step(true, "Skewer the Critics", () => true) { OptionKind = "Spectacle", Targets = ["Bob"], Expected = false };

        var done = await Play(t, alice, bob, 1, 0, spectacle);

        offered.Should().BeFalse("no opponent has lost life this turn (CR 702.118a)");
        done.Should().NotContain(spectacle);
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    [Validates("Skewer the Critics", 1)]
    public async Task SkewerTheCritics_SpectacleIsNotOffered_WhenOnlyTheCasterLostLife()
    {
        var alice = new Seat { Hand = ["Skewer the Critics"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob = new Seat { Hand = ["Lightning Bolt"], Lands = [CardSubtype.Mountain] };
        var t = Build(alice, bob);
        var offered = false;
        t.Observe = p => offered |= p.PlayerId == t.Alice.Id && p.LegalActions?.CastOptions?.Any(o => o.Kind == "Spectacle") == true;

        // Bob bolts Alice in her own upkeep: only the caster lost life.
        await Play(t, alice, bob, 1, 0,
            new Step(false, "Lightning Bolt", () => true) { Targets = ["Alice"] });

        t.Alice.LifeTotal.Should().Be(17, "Bob's Bolt hit Alice");
        offered.Should().BeFalse("spectacle needs an OPPONENT of the caster to have lost life (CR 702.118a)");
    }

    [Fact]
    [Validates("Skewer the Critics", 1)]
    public async Task SkewerTheCritics_SpectacleIsNotOffered_OnTheNextTurn()
    {
        var alice = new Seat { Hand = ["Lightning Bolt", "Skewer the Critics"], Lands = Lands(CardSubtype.Mountain, 1) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var offeredOnTurn = new List<int>();
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && p.LegalActions?.CastOptions?.Any(o => o.Kind == "Spectacle") == true)
                lock (offeredOnTurn) offeredOnTurn.Add(t.Facade.CurrentTurn);
        };

        // Turn 1: Bolt Bob with the only land; Skewer cannot be paid. Turn 3:
        // Bob's life loss was two turns ago, so spectacle is not offered.
        await Play(t, alice, bob, 3, 0,
            new Step(true, "Lightning Bolt", () => true) { Targets = ["Bob"] });

        t.Bob.LifeTotal.Should().Be(17);
        offeredOnTurn.Should().OnlyContain(n => n == 1, "life lost on an earlier turn does not count (CR 702.118a: this turn)");
    }
}
