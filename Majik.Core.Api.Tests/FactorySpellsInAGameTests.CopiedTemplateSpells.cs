using FluentAssertions;
using Majik.Core.Cards.Types;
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
}
