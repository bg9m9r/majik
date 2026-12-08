using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3705: the target pool the engine builds from a spell's printed target
/// words, in a real game through <see cref="GameFacade"/> with deck-built
/// cards and two remote seats (CR 115.1, 601.2c). Each test records what the
/// caster is offered and checks both what must and what must not be.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>Card names offered to Alice on her target prompts, in order.</summary>
    private static List<string> OfferedToAlice(Table t)
    {
        var offered = new List<string>();
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || !p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))) return;
            lock (offered)
            {
                offered.AddRange(p.Candidates?.Select(c => c.Name) ?? []);
                offered.AddRange(p.PlayerCandidates?.Select(c => c.Id == t.Alice.Id ? "Alice" : "Bob") ?? []);
            }
        };
        return offered;
    }

    [Fact]
    public async Task Unearth_IsOfferedYourCreatureCardsWithManaValue3OrLess_AndReturnsOne()
    {
        var alice = new Seat { Hand = ["Unearth"], Graveyard = ["Grizzly Bears", "Craw Wurm", "Lightning Bolt"], Lands = [CardSubtype.Swamp] };
        var bob = new Seat { Graveyard = ["Centaur Courser"] };
        var t = Build(alice, bob);
        var offered = OfferedToAlice(t);
        var bears = t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Unearth", () => true) { Targets = ["Grizzly Bears"] });

        offered.Should().Equal(new[] { "Grizzly Bears" },
            "a creature card with mana value 3 or less in its caster's graveyard is the only legal target");
        bears.Zone.Should().Be(ZoneType.Battlefield, "Unearth returns it to the battlefield");
        t.Alice.Zones.Battlefield.GetCards().Should().Contain(bears);
    }

    [Fact]
    public async Task DoomBlade_IsNotOfferedABlackCreature_AndDestroysTheGreenOne()
    {
        var alice = new Seat { Hand = ["Doom Blade"], Lands = Lands(CardSubtype.Swamp, 2) };
        var bob = new Seat { Battlefield = ["Dark Confidant", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = OfferedToAlice(t);
        var confidant = t.Find(t.Bob, "Dark Confidant", ZoneType.Battlefield)!;
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Doom Blade", () => true) { Targets = ["Grizzly Bears"] });

        offered.Should().Contain("Grizzly Bears").And.NotContain("Dark Confidant", "Doom Blade targets a nonblack creature");
        bears.Zone.Should().Be(ZoneType.Graveyard);
        confidant.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task Bedevil_IsOfferedArtifactsCreaturesAndPlaneswalkers_AndDestroysANoncreatureArtifact()
    {
        var alice = new Seat { Hand = ["Bedevil"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Mind Stone", "Grizzly Bears", "Ghostly Prison"] };
        var t = Build(alice, bob);
        var offered = OfferedToAlice(t);
        var stone = t.Find(t.Bob, "Mind Stone", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Bedevil", () => true) { Targets = ["Mind Stone"] });

        offered.Should().Contain(new[] { "Mind Stone", "Grizzly Bears" })
            .And.NotContain("Ghostly Prison", "an enchantment is not an artifact, creature or planeswalker");
        offered.Should().NotContain(c => c == "Swamp" || c == "Mountain", "a land is not one of the listed types");
        stone.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task HerosDownfall_IsOfferedAPlaneswalker_AndDestroysIt()
    {
        var alice = new Seat { Hand = ["Hero's Downfall"], Lands = Lands(CardSubtype.Swamp, 3) };
        var bob = new Seat { Hand = ["Karn, the Great Creator"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 4) };
        var t = Build(alice, bob);
        var offered = OfferedToAlice(t);
        var karn = t.Find(t.Bob, "Karn, the Great Creator", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 1,
            new Step(false, "Karn, the Great Creator", () => true),
            new Step(true, "Hero's Downfall", () => karn.Zone == ZoneType.Battlefield) { Targets = ["Karn, the Great Creator"] });

        offered.Should().Contain(new[] { "Karn, the Great Creator", "Grizzly Bears" });
        karn.Zone.Should().Be(ZoneType.Graveyard, "Hero's Downfall destroys target creature or planeswalker");
    }

    [Fact]
    public async Task PrismariCharm_DealsOneDamageToEachOfTwoTargets()
    {
        var alice = new Seat { Hand = ["Prismari Charm"], Lands = [CardSubtype.Island, CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Memnite"] };
        var t = Build(alice, bob);
        var offered = OfferedToAlice(t);
        var memnite = t.Find(t.Bob, "Memnite", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Prismari Charm", () => true) { Mode = 1, Targets = ["Bob+Memnite"] });

        offered.Should().Contain(new[] { "Memnite", "Alice", "Bob" }, "'one or two targets' is any target (CR 115.4)");
        t.Bob.LifeTotal.Should().Be(19);
        memnite.Zone.Should().Be(ZoneType.Graveyard, "the 1/1 takes 1 damage");
    }

    // Refused while splice is never offered (#4868); runs as written once it is.
    [Fact]
    public Task GoryosVengeance_ReturnsALegendaryCreatureCard_WithHaste_AndExilesItAtTheEndStep() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Goryo's Vengeance", GoryosVengeance_ReturnsALegendaryCreatureCard_WithHaste_AndExilesItAtTheEndStep_WhenCast);

    private async Task GoryosVengeance_ReturnsALegendaryCreatureCard_WithHaste_AndExilesItAtTheEndStep_WhenCast()
    {
        var alice = new Seat { Hand = ["Goryo's Vengeance"], Graveyard = ["Griselbrand", "Grizzly Bears"], Lands = Lands(CardSubtype.Swamp, 2) };
        var bob = new Seat { Graveyard = ["Thalia, Guardian of Thraben"] };
        var t = Build(alice, bob);
        var offered = OfferedToAlice(t);
        var griselbrand = t.Find(t.Alice, "Griselbrand", ZoneType.Graveyard)!;
        var onBattlefield = false;
        var hasty = false;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.StepStartedEvent>(e =>
        {
            if (e.StepType != Majik.Core.StateMachine.StepStateType.DeclareAttackers || griselbrand.Zone != ZoneType.Battlefield) return;
            onBattlefield = true;
            hasty = griselbrand is Majik.Core.Cards.Permanent { HasSummoningSickness: false };
        });

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Goryo's Vengeance", () => true) { Targets = ["Griselbrand"] });

        offered.Should().Equal(new[] { "Griselbrand" },
            "only a legendary creature card in its caster's graveyard is a legal target");
        onBattlefield.Should().BeTrue("it returns to the battlefield");
        hasty.Should().BeTrue("CR 702.10 — it gains haste");
        griselbrand.Zone.Should().Be(ZoneType.Exile, "CR 603.7 — it is exiled at the beginning of the next end step");
    }

    [Fact]
    public async Task AirshipCrash_IsOfferedArtifactsEnchantmentsAndFlyingCreatures_AndDestroysAnArtifact()
    {
        var alice = new Seat { Hand = ["Airship Crash"], Lands = Lands(CardSubtype.Forest, 3) };
        var bob = new Seat { Battlefield = ["Mind Stone", "Ghostly Prison", "Birds of Paradise", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = OfferedToAlice(t);
        var stone = t.Find(t.Bob, "Mind Stone", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Airship Crash", () => true) { Targets = ["Mind Stone"] });

        offered.Should().Contain(new[] { "Mind Stone", "Ghostly Prison", "Birds of Paradise" },
            "an artifact, an enchantment, or a creature with flying (CR 115.1)");
        offered.Should().NotContain("Grizzly Bears", "a creature without flying is not a legal target");
        stone.Zone.Should().Be(ZoneType.Graveyard);
    }

    // Refused while splice is never offered (#4868); runs as written once it is.
    [Fact]
    public Task GoryosVengeance_DoesNotExileTheCreature_IfItLeftAndCameBack() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Goryo's Vengeance", GoryosVengeance_DoesNotExileTheCreature_IfItLeftAndCameBack_WhenCast);

    private async Task GoryosVengeance_DoesNotExileTheCreature_IfItLeftAndCameBack_WhenCast()
    {
        var alice = new Seat
        {
            Hand = ["Goryo's Vengeance", "Lightning Bolt", "Unearth"], Graveyard = ["Thalia, Guardian of Thraben"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Mountain, CardSubtype.Mountain], // Thalia taxes the Bolt and Unearth
            AutoPay = true, // each spell taps only what it costs: surplus empties with the step (CR 500.4)
        };
        var t = Build(alice, new Seat());
        var thalia = t.Find(t.Alice, "Thalia, Guardian of Thraben", ZoneType.Graveyard)!;
        var returns = 0;
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, thalia) && e.ToZone == ZoneType.Battlefield) returns++;
        });

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Goryo's Vengeance", () => true) { Targets = ["Thalia, Guardian of Thraben"] },
            new Step(true, "Lightning Bolt", () => returns == 1 && thalia.Zone == ZoneType.Battlefield) { Targets = ["Thalia, Guardian of Thraben"] },
            new Step(true, "Unearth", () => returns == 1 && thalia.Zone == ZoneType.Graveyard) { Targets = ["Thalia, Guardian of Thraben"] });

        returns.Should().Be(2, "control: Goryo's Vengeance and then Unearth each returned her");
        thalia.Zone.Should().Be(ZoneType.Battlefield,
            "CR 400.7 — after she died and came back she is a new object, and Goryo's delayed exile does not follow her");
    }
}
