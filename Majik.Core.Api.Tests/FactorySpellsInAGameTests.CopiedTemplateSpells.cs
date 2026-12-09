using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5274 batch 2 — the spell templates (resource, damage, library, tokens,
/// counters, search, …) build a spell's effects for the player who cast it.
/// "You" is the controller of the spell as it resolves (CR 109.5, 608.2), and a
/// copy is controlled by whoever copied it (CR 707.10): Alice casts the spell,
/// Bob copies it with Reverberate, and the copy's "you" is Bob. The class is
/// every shared effect (<c>GrantedAbilityPlayerCaptureGuardTests</c>).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    [Fact]
    public async Task Divination_CopiedByBob_DrawsForBob()
    {
        var alice = new Seat { Hand = ["Divination"], Lands = Lands(CardSubtype.Island, 3) };
        var bob = new Seat { Hand = ["Reverberate"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var divination = t.Find(t.Alice, "Divination", ZoneType.Hand)!;
        var draws = new List<string>();
        t.Facade.EventBus.Subscribe<CardDrawnEvent>(e => { lock (draws) draws.Add(e.Player.Name); });

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Divination", () => true),
            new Step(false, "Reverberate", () => divination.Zone == ZoneType.Stack) { Targets = ["Divination"] });

        draws.Count(d => d == "Bob").Should().Be(2, "the copy of \"draw two cards\" is Bob's: Bob draws, not Alice");
        draws.Count(d => d == "Alice").Should().Be(2, "the original is Alice's");
    }

    [Fact]
    public async Task Boltwave_CopiedByBob_HitsTheOpponentsOfBob()
    {
        var alice = new Seat { Hand = ["Boltwave"], Lands = Lands(CardSubtype.Mountain, 4) };
        var bob = new Seat { Hand = ["Reverberate"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var wave = t.Find(t.Alice, "Boltwave", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Boltwave", () => true),
            new Step(false, "Reverberate", () => wave.Zone == ZoneType.Stack) { Targets = ["Boltwave"] });

        t.Alice.LifeTotal.Should().Be(17, "Bob's copy of \"3 damage to each opponent\" hits Bob's opponent");
        t.Bob.LifeTotal.Should().Be(17, "the original hits Alice's opponent, and the copy's \"each opponent\" is not Bob");
    }

    [Fact]
    public async Task Brainstorm_CopiedByBob_DrawsForBob()
    {
        var alice = new Seat { Hand = ["Brainstorm"], Lands = Lands(CardSubtype.Island, 1) };
        var bob = new Seat { Hand = ["Reverberate"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var brainstorm = t.Find(t.Alice, "Brainstorm", ZoneType.Hand)!;
        var draws = new List<string>();
        t.Facade.EventBus.Subscribe<CardDrawnEvent>(e => { lock (draws) draws.Add(e.Player.Name); });

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Brainstorm", () => true),
            new Step(false, "Reverberate", () => brainstorm.Zone == ZoneType.Stack) { Targets = ["Brainstorm"] });

        draws.Count(d => d == "Bob").Should().Be(3, "the copy of \"draw three cards\" is Bob's");
        draws.Count(d => d == "Alice").Should().Be(3);
    }

    [Fact]
    public async Task StrikeItRich_CopiedByBob_MakesBobsTreasure()
    {
        var alice = new Seat { Hand = ["Strike It Rich"], Lands = Lands(CardSubtype.Mountain, 1) };
        var bob = new Seat { Hand = ["Reverberate"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var spell = t.Find(t.Alice, "Strike It Rich", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Strike It Rich", () => true),
            new Step(false, "Reverberate", () => spell.Zone == ZoneType.Stack) { Targets = ["Strike It Rich"] });

        t.Bob.Zones.Battlefield.GetCards().Count(c => c.Name == "Treasure").Should().Be(1, "the copy's Treasure is its controller's");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Treasure").Should().Be(1);
    }

    // Tokens (CreateTokensSpell): "Create two 1/1 red Goblin creature tokens."
    [Fact]
    public async Task DragonFodder_CopiedByBob_MakesBobsGoblins()
    {
        var alice = new Seat { Hand = ["Dragon Fodder"], Lands = Lands(CardSubtype.Mountain, 2) };
        var bob = new Seat { Hand = ["Reverberate"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var spell = t.Find(t.Alice, "Dragon Fodder", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Dragon Fodder", () => true),
            new Step(false, "Reverberate", () => spell.Zone == ZoneType.Stack) { Targets = ["Dragon Fodder"] });

        t.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Count(c => c.IsToken).Should().Be(2, "CR 707.10: the copy's \"create\" is for Bob");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(c => c.IsToken).Should().Be(2);
    }

    // Counters (CreaturesGetPlusCounterSpell): "Put a +1/+1 counter on each creature you control."
    [Fact]
    public async Task BasrisSolidarity_CopiedByBob_CountersOnBobsCreatures()
    {
        var alice = new Seat { Hand = ["Basri's Solidarity"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Plains, 2) };
        var bob = new Seat { Hand = ["Reverberate"], Battlefield = ["Runeclaw Bear"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var spell = t.Find(t.Alice, "Basri's Solidarity", ZoneType.Hand)!;
        var bears = (Permanent)t.Find(t.Alice, "Grizzly Bears", ZoneType.Battlefield)!;
        var runeclaw = (Permanent)t.Find(t.Bob, "Runeclaw Bear", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Basri's Solidarity", () => true),
            new Step(false, "Reverberate", () => spell.Zone == ZoneType.Stack) { Targets = ["Basri's Solidarity"] });

        runeclaw.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "the copy's \"each creature you control\" is Bob's");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "only the original puts a counter on Alice's creature");
    }

    // Search (SearchLandToBattlefieldSpell, from Rampant Growth's factory): "Search your library for a
    // basic land card, put it onto the battlefield tapped, then shuffle."
    [Fact]
    public async Task RampantGrowth_CopiedByBob_SearchesBobsLibrary()
    {
        var alice = new Seat { Hand = ["Rampant Growth"], Library = ["Plains"], Picks = ["Plains"], Lands = Lands(CardSubtype.Forest, 2) };
        var bob = new Seat { Hand = ["Reverberate"], Library = ["Island"], Picks = ["Island"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var spell = t.Find(t.Alice, "Rampant Growth", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Rampant Growth", () => true),
            new Step(false, "Reverberate", () => spell.Zone == ZoneType.Stack) { Targets = ["Rampant Growth"] });

        // Bob's two Mountains and the basic land the copy found in his own library.
        var bobLands = t.Bob.Zones.Battlefield.GetCards().Where(c => c.Name != "Mountain").ToList();
        bobLands.Should().ContainSingle("CR 701.23a: the copy's controller searches their own library");
        bobLands[0].Owner.Should().BeSameAs(t.Bob, "and puts the land onto the battlefield under their control");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name != "Forest").Should().Be(1, "the original searches Alice's library, once");
    }

    // Library (LookAtTopPutKInHandSpell): "Look at the top four cards of your library. Put two of those
    // cards into your hand and the rest into your graveyard."
    [Fact]
    public async Task ScatteredThoughts_CopiedByBob_LooksAtBobsLibrary()
    {
        var alice = new Seat { Hand = ["Scattered Thoughts"], Lands = Lands(CardSubtype.Island, 4) };
        var bob = new Seat { Hand = ["Reverberate"], Lands = Lands(CardSubtype.Mountain, 2) };
        var t = Build(alice, bob);
        var spell = t.Find(t.Alice, "Scattered Thoughts", ZoneType.Hand)!;
        var bobLibrary = t.Bob.Zones.Library.GetCards().Count();
        var aliceLibrary = t.Alice.Zones.Library.GetCards().Count();

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Scattered Thoughts", () => true),
            new Step(false, "Reverberate", () => spell.Zone == ZoneType.Stack) { Targets = ["Scattered Thoughts"] });

        // Each library gave its opening hand and four cards to one Scattered Thoughts.
        (aliceLibrary - t.Alice.Zones.Library.GetCards().Count()).Should().Be(
            bobLibrary - t.Bob.Zones.Library.GetCards().Count(),
            "the copy looks at the top four of Bob's own library, the original at Alice's");
        t.Bob.Zones.Graveyard.GetCards().Count(c => c.Name != "Reverberate" && ReferenceEquals(c.Owner, t.Bob))
            .Should().Be(2, "the copy puts the other two of Bob's four into his graveyard");
    }
}
