using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 400.7 — what an object keeps when its card changes zones, in real games:
/// a permanent knows how the spell that became it was cast (CR 400.7d), and an
/// object that left remembers nothing it should not.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    // CR 400.7d / 702.33e — the permanent's "if it was kicked" ability reads
    // the spell that became it (#3778).
    [Theory]
    [InlineData("Kicked", 15)] // Bears 3 + the hasty Bushwhacker 2
    [InlineData(null, 18)] // the Bears alone
    public async Task GoblinBushwhacker_PumpsAndHastesOnlyWhenKicked(string? option, int bobLife)
    {
        var alice = new Seat { Hand = ["Goblin Bushwhacker"], Battlefield = ["Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 2), AutoPay = true, Attackers = ["Grizzly Bears", "Goblin Bushwhacker"] };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Goblin Bushwhacker", () => true) { OptionKind = option });

        t.Find(t.Alice, "Goblin Bushwhacker", ZoneType.Battlefield).Should().NotBeNull("it resolved");
        t.Bob.LifeTotal.Should().Be(bobLife);
    }

    [Theory]
    [InlineData("Kicked", ZoneType.Hand)]
    [InlineData(null, ZoneType.Graveyard)]
    public async Task MurasaSproutling_ReturnsAKickerCardOnlyWhenKicked(string? option, ZoneType chant)
    {
        var alice = new Seat { Hand = ["Murasa Sproutling"], Graveyard = ["Orim's Chant"], Lands = Lands(CardSubtype.Forest, 5), AutoPay = true };
        var t = Build(alice, new Seat());

        await Play(t, alice, new Seat(), 1, 0,
            new Step(true, "Murasa Sproutling", () => true) { OptionKind = option, Targets = ["Orim's Chant"] });

        t.Find(t.Alice, "Murasa Sproutling", ZoneType.Battlefield).Should().NotBeNull("it resolved");
        t.Find(t.Alice, "Orim's Chant", chant).Should().NotBeNull();
    }

    // CR 400.7 — a countered creature spell was cast; the card in the graveyard
    // was not, so Containment Priest exiles it when it is returned.
    [Fact]
    public async Task ACounteredCreature_ReturnedFromTheGraveyard_WasNotCast()
    {
        var alice = new Seat { Hand = ["Grizzly Bears", "Unearth"], Lands = [CardSubtype.Forest, CardSubtype.Forest, CardSubtype.Swamp], AutoPay = true };
        var bob = new Seat { Hand = ["Counterspell"], Battlefield = ["Containment Priest"], Lands = Lands(CardSubtype.Island, 2), AutoPay = true };
        var t = Build(alice, bob);
        var bears = t.Find(t.Alice, "Grizzly Bears", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Grizzly Bears", () => true),
            new Step(false, "Counterspell", () => bears.Zone == ZoneType.Stack) { Targets = ["Grizzly Bears"] },
            new Step(true, "Unearth", () => bears.Zone == ZoneType.Graveyard) { Targets = ["Grizzly Bears"] });

        bears.Zone.Should().Be(ZoneType.Exile);
    }

    // CR 715.3d / 400.7 — the permission to cast the creature belongs to the
    // card in exile.
    [Fact]
    public async Task BrazenBorrower_AfterItsAdventure_IsCastFromExile()
    {
        var alice = new Seat { Hand = ["Brazen Borrower"], Lands = Lands(CardSubtype.Island, 5), AutoPay = true };
        var bob = new Seat { Battlefield = ["Grizzly Bears"] };
        var t = Build(alice, bob);
        var borrower = t.Find(t.Alice, "Brazen Borrower", ZoneType.Hand)!;

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Brazen Borrower", () => true) { OptionKind = "Adventure", CastName = "Petty Theft", Targets = ["Grizzly Bears"] },
            new Step(true, "Brazen Borrower", () => borrower.Zone == ZoneType.Exile) { From = ZoneType.Exile, OptionKind = "FromExile" });

        borrower.Zone.Should().Be(ZoneType.Battlefield);
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Hand).Should().NotBeNull();
    }
}
