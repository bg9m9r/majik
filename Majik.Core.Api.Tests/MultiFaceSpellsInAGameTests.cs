using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Issue 3623 — multi-face spells in a real game. A modal double-faced card's
/// front face is cast as itself and resolves with its printed effect. Every
/// front face below is in a built-in deck.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    [Fact]
    public async Task SinkIntoStupor_ReturnsTheTargetToItsOwnersHand()
    {
        var alice = new Seat { Hand = ["Sink into Stupor"], Lands = Lands(CardSubtype.Island, 3) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sink into Stupor", () => true) { OptionKind = "Normal", Targets = ["Grizzly Bears"] });

        bears.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task SinkIntoStupor_ReturnsATargetSpellToItsOwnersHand()
    {
        var alice = new Seat { Hand = ["Sink into Stupor"], Lands = Lands(CardSubtype.Island, 3) };
        var bob = new Seat { Hand = ["Mind Stone"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var stone = t.Find(t.Bob, "Mind Stone", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 1,
            new Step(false, "Mind Stone", () => true),
            new Step(true, "Sink into Stupor", () => stone.Zone == ZoneType.Stack) { OptionKind = "Normal", Targets = ["Mind Stone"] });

        stone.Zone.Should().Be(ZoneType.Hand, "a target spell returns to its owner's hand");
    }

    [Fact]
    public async Task AModalDoubleFacedCard_OffersEachFace_AsACastOption()
    {
        var alice = new Seat { Hand = ["Sink into Stupor"], Lands = Lands(CardSubtype.Island, 3) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var sink = t.Find(t.Alice, "Sink into Stupor", ZoneType.Hand)!;
        var labels = new HashSet<string>();
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || p.LegalActions?.CastOptions is not { } options) return;
            lock (labels) foreach (var o in options.Where(o => o.CardInstanceId == sink.InstanceId)) labels.Add($"{o.Kind}|{o.Label}|{o.ManaCost}");
        };

        await Play(t, alice, bob, 1, 0);

        labels.Should().Contain("Normal|Cast Sink into Stupor|{1}{U}{U}");
        labels.Should().Contain("BackFace|Play Soporific Springs (land)|{0}");
    }

    /// <summary>
    /// A front face with no live definition (Kazuul's Fury, listed in
    /// UnsupportedSpells.ModalDoubleFacedFrontFaces) is not offered as a cast,
    /// with mana for it; its back face still is.
    /// </summary>
    [Fact]
    public async Task AFrontFaceWithoutADefinition_IsNotOffered_ButTheBackFaceIs()
    {
        var alice = new Seat { Hand = ["Kazuul's Fury"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var fury = t.Find(t.Alice, "Kazuul's Fury", ZoneType.Hand)!;
        var kinds = new HashSet<string>();
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || p.LegalActions?.CastOptions is not { } options) return;
            lock (kinds) foreach (var o in options.Where(o => o.CardInstanceId == fury.InstanceId)) kinds.Add(o.Kind);
        };

        await Play(t, alice, bob, 1, 0);

        kinds.Should().BeEquivalentTo(new[] { "BackFace" }, "only the back face (Kazuul's Cliffs) can be played");
        t.Cast.Should().NotContain("Kazuul's Fury");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SoporificSprings_PlayedAsTheBackFace_PaysThreeLifeOrEntersTapped(bool pay)
    {
        var alice = new Seat { Hand = ["Sink into Stupor"], No = pay ? [] : ["life"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sink into Stupor", () => true) { OptionKind = "BackFace", Expected = false });

        var springs = t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should()
            .ContainSingle(l => l.Name == "Soporific Springs", "the back face is played as a land").Subject;
        t.Alice.Zones.Hand.GetCards().Should().NotContain(c => c.Name == "Sink into Stupor");
        t.Cast.Should().NotContain("Sink into Stupor", "playing a land is not casting a spell");
        springs.IsTapped.Should().Be(!pay);
        t.Alice.LifeTotal.Should().Be(pay ? 17 : 20);
    }

    // #4006 review (F4): the pay-3-life land faces in the built-in decks,
    // built by their own factory with the game's bus when played (CR 712.3).
    [Theory]
    [InlineData("Shatterskull Smashing", "Shatterskull, the Hammer Pass", true)]
    [InlineData("Shatterskull Smashing", "Shatterskull, the Hammer Pass", false)]
    [InlineData("Sea Gate Restoration", "Sea Gate, Reborn", true)]
    [InlineData("Sea Gate Restoration", "Sea Gate, Reborn", false)]
    public async Task APayThreeLifeLandFace_PlayedAsTheBackFace_PaysThreeLifeOrEntersTapped(string front, string back, bool pay)
    {
        var alice = new Seat { Hand = [front], No = pay ? [] : ["life"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, front, () => true) { OptionKind = "BackFace", Expected = false });

        var land = t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should()
            .ContainSingle(l => l.Name == back, "the back face is played as a land").Subject;
        land.IsTapped.Should().Be(!pay);
        t.Alice.LifeTotal.Should().Be(pay ? 17 : 20);
    }

    // #4006 review (F4): these fronts carried no castable back face, so their
    // land face could not be played; it now can, and enters tapped.
    [Theory]
    [InlineData("Fell the Profane", "Fell Mire", true)]
    [InlineData("Boggart Trawler", "Boggart Bog", true)]
    [InlineData("Legion Leadership", "Legion Stronghold", false)]
    [InlineData("Witch Enchanter", "Witch-Blessed Meadow", true)]
    public async Task ALandFace_ThatCouldNotBePlayed_IsPlayedAsTheBackFace(string front, string back, bool paysLife)
    {
        var alice = new Seat { Hand = [front], No = ["life"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, front, () => true) { OptionKind = "BackFace", Expected = false });

        var land = t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should()
            .ContainSingle(l => l.Name == back, "the back face is played as a land").Subject;
        land.IsTapped.Should().BeTrue(paysLife ? "she did not pay 3 life" : "it enters tapped");
        t.Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task ValakutStoneforge_PlayedAsTheBackFace()
    {
        var alice = new Seat { Hand = ["Valakut Awakening"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Valakut Awakening", () => true) { OptionKind = "BackFace", Expected = false });

        t.Alice.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Valakut Stoneforge");
        t.Alice.Zones.Hand.GetCards().Should().NotContain(c => c.Name == "Valakut Awakening");
    }

    [Fact]
    public async Task FellTheProfane_DestroysTheTargetCreature()
    {
        var alice = new Seat { Hand = ["Fell the Profane"], Lands = Lands(CardSubtype.Swamp, 4) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Fell the Profane", () => true) { OptionKind = "Normal", Targets = ["Grizzly Bears"] });

        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task JwariDisruption_CountersASpellWhoseControllerCannotPayOne()
    {
        var alice = new Seat { Hand = ["Jwari Disruption"], Lands = Lands(CardSubtype.Island, 2) };
        var bob = new Seat { Hand = ["Mind Stone"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var stone = t.Find(t.Bob, "Mind Stone", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 1,
            new Step(false, "Mind Stone", () => true),
            new Step(true, "Jwari Disruption", () => stone.Zone == ZoneType.Stack) { OptionKind = "Normal", Targets = ["Mind Stone"] });

        stone.Zone.Should().Be(ZoneType.Graveyard, "Bob spent both lands on Mind Stone and cannot pay {1}");
    }

    [Fact]
    public async Task ValakutAwakening_BottomsTheChosenCards_AndDrawsThatManyPlusOne()
    {
        var alice = new Seat
        {
            Hand = ["Valakut Awakening", "Grizzly Bears"],
            Lands = Lands(CardSubtype.Mountain, 3),
            Picks = ["Grizzly Bears"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bears = t.Find(t.Alice, "Grizzly Bears", ZoneType.Hand)!;
        var awakening = t.Find(t.Alice, "Valakut Awakening", ZoneType.Hand)!;
        var before = -1;
        var after = HandOnceResolved(t, awakening);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Valakut Awakening", () => { before = t.Alice.Zones.Hand.Count; return true; }) { OptionKind = "Normal" });

        t.Alice.Zones.Library.GetCards().Last().Should().BeSameAs(bears, "the chosen card goes on the bottom");
        after().Should().Be(before - 1 - 1 + 2, "one card bottomed (of any number), two drawn");
    }

    [Fact]
    public async Task SeaGateRestoration_DrawsCardsEqualToHandSizePlusOne()
    {
        var alice = new Seat { Hand = ["Sea Gate Restoration"], Lands = Lands(CardSubtype.Island, 7) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var restoration = t.Find(t.Alice, "Sea Gate Restoration", ZoneType.Hand)!;
        var before = -1;
        var after = HandOnceResolved(t, restoration);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sea Gate Restoration", () => { before = t.Alice.Zones.Hand.Count; return true; }) { OptionKind = "Normal" });

        var rest = before - 1;
        after().Should().Be(rest + rest + 1, "draw cards equal to the cards in hand plus one");
    }

    [Fact]
    public async Task WaterloggedTeachings_PutsAnInstantFromTheLibraryIntoTheHand()
    {
        var alice = new Seat
        {
            Hand = ["Waterlogged Teachings"],
            Library = ["Lightning Bolt"],
            Lands = Lands(CardSubtype.Island, 4),
            Picks = ["Lightning Bolt"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bolt = t.Find(t.Alice, "Lightning Bolt", ZoneType.Library)!;

        await Play(t, alice, bob, 1, 0, new Step(true, "Waterlogged Teachings", () => true) { OptionKind = "Normal" });

        bolt.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task LegionLeadership_DoublesTheTargetsPower_AndGivesItFirstStrike()
    {
        var alice = new Seat { Hand = ["Legion Leadership"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bears = (Creature)t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield)!;
        var leadership = t.Find(t.Alice, "Legion Leadership", ZoneType.Hand)!;
        int? power = null;
        bool? firstStrike = null;
        t.Observe = p =>
        {
            if (power is null && leadership.Zone == ZoneType.Graveyard)
            {
                power = bears.GetPower();
                firstStrike = bears.HasEffectiveKeyword("First Strike") || bears.HasEffectiveKeyword("First strike");
            }
        };

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Legion Leadership", () => true) { OptionKind = "Normal", Targets = ["Grizzly Bears"] });

        power.Should().Be(4);
        firstStrike.Should().BeTrue();
    }

    [Fact]
    public async Task ShatterskullSmashing_DealsXDamageToTheTarget()
    {
        var alice = new Seat { Hand = ["Shatterskull Smashing"], Lands = Lands(CardSubtype.Mountain, 4) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Shatterskull Smashing", () => true) { OptionKind = "Normal", Targets = ["Grizzly Bears"], Xs = [2] });

        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task SunderingEruption_DestroysTheTargetLand()
    {
        var alice = new Seat { Hand = ["Sundering Eruption"], Lands = Lands(CardSubtype.Mountain, 3) };
        var bob = new Seat { Lands = [CardSubtype.Forest] };
        var t = Build(alice, bob);
        var forest = t.Find(t.Bob, "Forest", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Sundering Eruption", () => true) { OptionKind = "Normal", Targets = ["Forest"] });

        forest.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task SunderingEruption_WithCreaturesOnTheBattlefield_CreaturesWithoutFlyingCannotBlockThisTurn()
    {
        // #3665 — the restriction's "without flying" test read the creature's
        // characteristics inside the layer pass it was part of and recursed
        // until the process died. Now: the land is destroyed, the Bears cannot
        // block, the Lions' 2 damage goes through.
        var alice = new Seat { Hand = ["Sundering Eruption"], Lands = Lands(CardSubtype.Mountain, 3), Battlefield = ["Savannah Lions"], Attackers = ["Savannah Lions"] };
        var bob = new Seat { Lands = [CardSubtype.Forest], Battlefield = ["Grizzly Bears"], Blocks = [("Grizzly Bears", "Savannah Lions")] };
        var t = Build(alice, bob);
        var forest = t.Find(t.Bob, "Forest", ZoneType.Battlefield)!;
        var faults = new List<string>();
        void OnFault(Exception ex, string context) { lock (faults) faults.Add(context); }
        GameFacade.ContainedFaultReported += OnFault;
        try
        {
            await Play(t, alice, bob, 1, 0,
                new Step(true, "Sundering Eruption", () => true) { OptionKind = "Normal", Targets = ["Forest"] });
        }
        finally { GameFacade.ContainedFaultReported -= OnFault; }

        forest.Zone.Should().Be(ZoneType.Graveyard);
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield).Should().NotBeNull("it could not block, so it did not die");
        t.Bob.LifeTotal.Should().Be(18, "the unblocked Lions dealt 2");
        faults.Where(f => f.Contains("layer pass")).Should().BeEmpty("the restriction is not part of the layer pass");
    }

    [Fact]
    public async Task SuppressionRay_TapsAllCreaturesTheTargetPlayerControls()
    {
        var alice = new Seat { Hand = ["Suppression Ray"], Lands = Lands(CardSubtype.Plains, 5) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Centaur Courser"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Suppression Ray", () => true) { OptionKind = "Normal", Targets = ["Bob"], Xs = [0] });

        t.Bob.Zones.Battlefield.GetCards().OfType<Creature>().Should().OnlyContain(c => c.IsTapped);
    }

    [Fact]
    public async Task RazorgrassAmbush_DealsThreeDamageToAnAttackingCreature()
    {
        var alice = new Seat { Hand = ["Razorgrass Ambush"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Attackers = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;
        var blocksDeclared = false;
        t.Observe = p => blocksDeclared |= p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand));

        await Play(t, alice, bob, 1, 1,
            new Step(true, "Razorgrass Ambush", () => blocksDeclared) { OptionKind = "Normal", Targets = ["Grizzly Bears"] });

        bears.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.LifeTotal.Should().Be(20);
    }

    /// <summary>
    /// The other implemented modal double-faced spells (not in a built-in
    /// deck): each front face, offered as the "Normal" cast option, is cast
    /// for its own cost and resolves with its printed effect.
    /// </summary>
    [Theory]
    [InlineData("Zof Consumption")]
    [InlineData("Spikefield Hazard")]
    [InlineData("Hagra Mauling")]
    [InlineData("Kabira Takedown")]
    [InlineData("Khalni Ambush")]
    [InlineData("Vastwood Fortification")]
    [InlineData("Song-Mad Treachery")]
    [InlineData("Bala Ged Recovery")]
    [InlineData("Ondu Inversion")]
    [InlineData("Emeria's Call")]
    [InlineData("Malakir Rebirth")]
    [InlineData("Agadeem's Awakening")]
    [InlineData("Turntimber Symbiosis")]
    public async Task OtherModalDoubleFacedSpells_TheFrontFaceResolves(string card)
    {
        var lands = new[] { CardSubtype.Plains, CardSubtype.Island, CardSubtype.Swamp, CardSubtype.Mountain, CardSubtype.Forest }
            .SelectMany(s => Enumerable.Repeat(s, 3)).ToArray();
        var alice = new Seat
        {
            Hand = [card],
            Battlefield = ["Grizzly Bears"],
            Graveyard = ["Lightning Bolt"],
            Lands = lands,
            LibraryTop = card == "Turntimber Symbiosis" ? ["Grizzly Bears"] : [],
            Picks = ["Lightning Bolt", "Grizzly Bears"],
        };
        var bob = new Seat { Battlefield = ["Savannah Lions"] };
        var t = Build(alice, bob);
        var bobBears = t.Find(t.Bob, "Savannah Lions", ZoneType.Battlefield)!;
        var aliceBears = (Creature)t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield)!;
        var spell = t.Find(t.Alice, card, ZoneType.Hand)!;
        var targets = card switch
        {
            "Spikefield Hazard" => new[] { "Bob" },
            "Hagra Mauling" or "Kabira Takedown" or "Song-Mad Treachery" => new[] { "Savannah Lions" },
            "Khalni Ambush" => new[] { "Grizzly Bears", "Savannah Lions" },
            "Vastwood Fortification" => new[] { "Grizzly Bears" },
            _ => Array.Empty<string>(),
        };
        Majik.Core.Players.Player? controllerOnceResolved = null;
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && controllerOnceResolved is null && spell.Zone == ZoneType.Graveyard)
                controllerOnceResolved = ((Permanent)bobBears).Controller;
        };
        // Agadeem's Awakening: X = 0 returns nothing; a resolved cast is the check.
        var xs = card == "Agadeem's Awakening" ? new[] { 0 } : Array.Empty<int>();

        await Play(t, alice, bob, 1, 0,
            new Step(true, card, () => true) { OptionKind = "Normal", Targets = targets, Xs = xs });

        spell.Zone.Should().Be(ZoneType.Graveyard, "the front face resolved");
        switch (card)
        {
            case "Zof Consumption":
                t.Bob.LifeTotal.Should().Be(16); t.Alice.LifeTotal.Should().Be(24); break;
            case "Spikefield Hazard":
                t.Bob.LifeTotal.Should().Be(19); break;
            case "Hagra Mauling":
            case "Kabira Takedown":
            case "Khalni Ambush":
                bobBears.Zone.Should().Be(ZoneType.Graveyard); break;
            case "Vastwood Fortification":
                ((Creature)t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield)!).Power.Should().Be(3); break;
            case "Song-Mad Treachery":
                controllerOnceResolved.Should().BeSameAs(t.Alice, "control is gained until end of turn"); break;
            case "Bala Ged Recovery":
                t.Alice.Zones.Hand.GetCards().Should().Contain(c => c.Name == "Lightning Bolt"); break;
            case "Ondu Inversion":
                bobBears.Zone.Should().Be(ZoneType.Graveyard);
                t.Alice.Zones.Battlefield.GetCards().Should().NotContain(aliceBears); break;
            case "Emeria's Call":
                t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name.Contains("Angel")).Should().Be(2); break;
            case "Turntimber Symbiosis":
                t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Grizzly Bears").Should().Be(2); break;
        }
    }
    /// <summary>The caster's hand size at its first prompt after the spell has
    /// left the stack for the graveyard (before the cleanup step's discard).</summary>
    private static Func<int> HandOnceResolved(Table t, ICard spell)
    {
        var count = -1;
        t.Observe = p =>
        {
            if (p.PlayerId == t.Alice.Id && count < 0 && spell.Zone == ZoneType.Graveyard)
                count = t.Alice.Zones.Hand.Count;
        };
        return () => count;
    }
}