using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3963 — real-game proofs for the keyword mechanisms of
/// <see cref="Majik.Core.Abilities.KeywordEnforcement"/> that no other test
/// proves: combat, targeting, timing and protection. Each plays a card from
/// the validated decks whose keyword the snapshot lists as enforced, and
/// checks that the keyword's effect happens.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    [Fact]
    [ProvesKeywordMechanism("combat", "Goblin Guide", "Haste")]
    public async Task GoblinGuide_CastThisTurn_AttacksAtOnce()
    {
        var alice = new Seat { Hand = ["Goblin Guide"], Lands = [CardSubtype.Mountain], Attackers = ["Goblin Guide"] };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Goblin Guide", () => true));

        t.Bob.LifeTotal.Should().Be(18, "haste lets the Guide attack the turn it came under Alice's control (CR 702.10)");
    }

    [Fact]
    [ProvesKeywordMechanism("targeting", "Slippery Bogle", "Hexproof")]
    public async Task SlipperyBogle_IsNotOfferedToAnOpponentsBolt()
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Slippery Bogle", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = new List<string>();
        t.Observe = p => { if (p.Candidates is { } c && p.PlayerId == t.Alice.Id) lock (offered) offered.AddRange(c.Select(x => x.Name)); };

        await Play(t, alice, bob, 1, 0, new Step(true, "Lightning Bolt", () => true) { Targets = ["Grizzly Bears"] });

        offered.Should().Contain("Grizzly Bears").And.NotContain("Slippery Bogle", "hexproof: an opponent's spell cannot target it (CR 702.11b)");
        t.Find(t.Bob, "Slippery Bogle", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    [ProvesKeywordMechanism("timing", "Orcish Bowmasters", "Flash")]
    public async Task OrcishBowmasters_IsCastOnTheOpponentsTurn()
    {
        var alice = new Seat { Hand = ["Orcish Bowmasters"], Lands = Lands(CardSubtype.Swamp, 2) };
        var bob = new Seat();
        var t = Build(alice, bob);

        // Slot 0: Alice takes turn 1, Bob turn 2.
        await Play(t, alice, bob, 2, 0,
            new Step(true, "Orcish Bowmasters", () => t.Facade.CurrentTurn == 2) { Targets = ["Bob"] });

        t.Cast.Should().Contain("Orcish Bowmasters", "flash lets a creature be cast on an opponent's turn (CR 702.8a)");
        t.Find(t.Alice, "Orcish Bowmasters", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    [ProvesKeywordMechanism("protection", "Kor Firewalker", "Protection from red")]
    public async Task KorFirewalker_IsNotOfferedToARedBolt()
    {
        var alice = new Seat { Hand = ["Lightning Bolt"], Lands = [CardSubtype.Mountain] };
        var bob = new Seat { Battlefield = ["Kor Firewalker", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var offered = new List<string>();
        t.Observe = p => { if (p.Candidates is { } c && p.PlayerId == t.Alice.Id) lock (offered) offered.AddRange(c.Select(x => x.Name)); };

        await Play(t, alice, bob, 1, 0, new Step(true, "Lightning Bolt", () => true) { Targets = ["Grizzly Bears"] });

        offered.Should().Contain("Grizzly Bears").And.NotContain("Kor Firewalker",
            "protection from red: a red spell cannot target it (CR 702.16b)");
        t.Find(t.Bob, "Kor Firewalker", ZoneType.Battlefield).Should().NotBeNull();
    }
}
