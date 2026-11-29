using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// The "As an additional cost to cast this spell, pay X life." class (Toxic
/// Deluge, Vicious Rivalry, Bond of Agony, Fix What's Broken), in real games
/// through <see cref="GameFacade"/> with deck-built cards and two remote
/// seats. X is announced with the cast (CR 601.2b) and paid as life with the
/// spell's costs (CR 601.2f, 601.2h, 119.4), not as mana unless the mana cost
/// has {X}.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    [Fact]
    [Validates("Toxic Deluge", 0)]
    public Task ToxicDeluge_Characteristics_ThreeManaOneBlack_ASorcery() =>
        ProveSpellCharacteristics("Toxic Deluge", CardSubtype.Swamp, CardSubtype.Forest, 3, instant: false, ["Grizzly Bears"]);

    [Fact]
    [Validates("Toxic Deluge", 1)]
    [Validates("Toxic Deluge", 2)]
    public async Task ToxicDeluge_PaysXLife_NotMana_AndGivesEveryCreatureMinusX()
    {
        var alice = new Seat { Hand = ["Toxic Deluge"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Swamp, 3) };
        var bob = new Seat { Battlefield = ["Grizzly Bears", "Craw Wurm"] };
        var t = Build(alice, bob);
        var wurm = (Permanent)t.Find(t.Bob, "Craw Wurm", ZoneType.Battlefield)!;
        // The Wurm's power and toughness as each turn's prompts see it.
        var byTurn = new Dictionary<int, string>();
        t.Observe = _ => { lock (byTurn) byTurn[t.Facade.CurrentTurn] = $"{wurm.GetEffectivePower()}/{wurm.GetEffectiveToughness()}"; };

        await Play(t, alice, bob, 2, 0,
            new Step(true, "Toxic Deluge", () => t.Facade.CurrentTurn == 1) { Xs = [2] });

        t.Alice.LifeTotal.Should().Be(18, "X = 2 is paid as 2 life (CR 119.4)");
        t.Bob.LifeTotal.Should().Be(20);
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Toxic Deluge",
            "it was cast with its three mana: X is not paid with mana");
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Grizzly Bears", "a 2/2 gets -2/-2");
        t.Bob.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Grizzly Bears", "every creature, both sides");
        wurm.Zone.Should().Be(ZoneType.Battlefield, "a 6/4 survives -2/-2");
        byTurn.Keys.Should().Contain(new[] { 1, 2 });
        byTurn[2].Should().Be("6/4", "-X/-X lasts until end of turn: on turn 2 the Wurm is a 6/4 again");
    }

    /// <summary>#3925 — CR 119.4: X equal to the caster's life total is
    /// paid; the caster is then at 0 and loses (CR 704.5a).</summary>
    [Fact]
    [Validates("Toxic Deluge", 1)]
    public async Task ToxicDeluge_XEqualToLife_IsPaid_AndTheCasterLoses()
    {
        var alice = new Seat { Hand = ["Toxic Deluge"], Lands = Lands(CardSubtype.Swamp, 3) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        await Play(t, alice, bob, 1, 0, new Step(true, "Toxic Deluge", () => true) { Xs = [20] });

        t.Cast.Should().Contain("Toxic Deluge", "20 life can be paid from 20");
        t.Alice.LifeTotal.Should().Be(0);
        t.Alice.HasLost.Should().BeTrue("a player at 0 life loses the game (CR 704.5a)");
        // Alice is at 0 as the cost is paid, so the state-based check before
        // anyone gets priority ends the game before Toxic Deluge resolves.
        bears.Zone.Should().Be(ZoneType.Battlefield, "the game ended before the spell resolved (CR 704.3)");
    }

    [Fact]
    [Validates("Toxic Deluge", 1)]
    public async Task ToxicDeluge_CannotPayMoreLifeThanItsCasterHas()
    {
        var alice = new Seat { Hand = ["Toxic Deluge"], Lands = Lands(CardSubtype.Swamp, 3) };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;

        var cast = new Step(true, "Toxic Deluge", () => true) { Xs = [21], Expected = false };
        var done = await Play(t, alice, bob, 1, 0, cast);

        done.Should().Contain(cast, "control: the cast was made with X = 21");
        t.Cast.Should().NotContain("Toxic Deluge", "the cast is illegal");

        t.Alice.LifeTotal.Should().Be(20, "CR 119.4 — 21 life can't be paid from 20, so nothing is paid");
        t.Alice.Zones.Hand.GetCards().Should().Contain(c => c.Name == "Toxic Deluge", "the illegal cast is rewound (CR 731.1)");
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task ViciousRivalry_PaysXLife_AndDestroysArtifactsAndCreaturesWithManaValueXOrLess()
    {
        var alice = new Seat { Hand = ["Vicious Rivalry"], Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Forest] };
        var bob = new Seat { Battlefield = ["Mind Stone", "Grizzly Bears", "Memnite", "Craw Wurm", "Ghostly Prison"] };
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Vicious Rivalry", () => true) { Xs = [2] });

        t.Alice.LifeTotal.Should().Be(18);
        var left = t.Bob.Zones.Battlefield.GetCards().Select(c => c.Name).ToList();
        left.Should().NotContain(new[] { "Mind Stone", "Grizzly Bears", "Memnite" }, "artifacts and creatures with mana value 2 or less");
        left.Should().Contain(new[] { "Craw Wurm", "Ghostly Prison" }, "mana value 6, and an enchantment");
    }

    [Fact]
    public async Task BondOfAgony_PaysXManaAndXLife_AndEachOtherPlayerLosesX()
    {
        var alice = new Seat { Hand = ["Bond of Agony"], Lands = Lands(CardSubtype.Swamp, 4) };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Bond of Agony", () => true) { Xs = [3] });

        t.Alice.LifeTotal.Should().Be(17, "X = 3 is also paid as 3 life");
        t.Bob.LifeTotal.Should().Be(17, "each other player loses X life");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsTapped).Should().Be(4,
            "its mana cost {X}{B} with X = 3 is four mana");
    }

    [Fact]
    public async Task FixWhatsBroken_PaysXLife_AndReturnsEachArtifactAndCreatureCardWithManaValueX()
    {
        var alice = new Seat
        {
            Hand = ["Fix What's Broken"], Graveyard = ["Grizzly Bears", "Mind Stone", "Craw Wurm", "Memnite", "Lightning Bolt"],
            Lands = [CardSubtype.Plains, CardSubtype.Plains, CardSubtype.Swamp, CardSubtype.Swamp],
        };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Fix What's Broken", () => true) { Xs = [2] });

        t.Alice.LifeTotal.Should().Be(18);
        var back = t.Alice.Zones.Battlefield.GetCards().Select(c => c.Name).ToList();
        back.Should().Contain(new[] { "Grizzly Bears", "Mind Stone" }, "artifact and creature cards with mana value 2");
        back.Should().NotContain(new[] { "Craw Wurm", "Memnite" }, "mana value 6 and 0");
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Lightning Bolt");
    }
}
