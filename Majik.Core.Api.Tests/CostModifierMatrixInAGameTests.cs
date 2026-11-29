using FluentAssertions;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Issue 3779 (and 3803 for X) — CR 601.2f: one calculation gives the total
/// cost of every cast. The base (mana cost, alternative cost or {0}) plus the
/// chosen X and additional costs, plus increases, less reductions with the
/// generic part floored once, then a minimum last. Each case checks that the
/// mana prompt asks that total and the lands paid match it.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    // Issue 3803's example: the reduction applies to the total including X.
    // March of Reckless Joy {X}{R}, X = 2, with Ruby Medallion: {1}{R}.
    [Fact]
    public async Task MarchOfRecklessJoy_XIsTwo_WithRubyMedallion_CostsOneAndR()
    {
        var alice = new Seat
        {
            Hand = ["March of Reckless Joy"], Battlefield = ["Ruby Medallion"],
            LibraryTop = ["Grizzly Bears", "Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 3), AutoPay = true,
        };

        await CastAndCheckCost(alice, new Seat(), 0,
            new Step(true, "March of Reckless Joy", () => true) { Xs = [2] }, "{1}{R}", 2, checkOption: false);
    }

    // Tax, reduction and X together: 2 + 1 - 1 = {2}{R}.
    [Fact]
    public async Task MarchOfRecklessJoy_XIsTwo_WithThaliaAndRubyMedallion_CostsTwoAndR()
    {
        var alice = new Seat
        {
            Hand = ["March of Reckless Joy"], Battlefield = ["Ruby Medallion"],
            LibraryTop = ["Grizzly Bears", "Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 4), AutoPay = true,
        };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };

        await CastAndCheckCost(alice, bob, 0,
            new Step(true, "March of Reckless Joy", () => true) { Xs = [2] }, "{2}{R}", 3, checkOption: false);
    }

    // A minimum applies once X is chosen: X = 0 under Trinisphere is {2}{R};
    // X = 2 with Ruby Medallion is {1}{R}, raised to {2}{R}.
    [Theory]
    [InlineData(0, false)]
    [InlineData(2, true)]
    public async Task MarchOfRecklessJoy_WithTrinisphere_CostsAtLeastThree(int x, bool medallion)
    {
        var alice = new Seat
        {
            Hand = ["March of Reckless Joy"], Battlefield = medallion ? ["Ruby Medallion"] : [],
            LibraryTop = ["Grizzly Bears", "Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 4), AutoPay = true,
        };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        await CastAndCheckCost(alice, bob, 0,
            new Step(true, "March of Reckless Joy", () => true) { Xs = [x] }, "{2}{R}", 3, checkOption: false);
    }

    // An X spell under Trinisphere: Wrath of the Skies {X}{W}{W} with X = 0
    // is raised to {1}{W}{W}; with X = 2 its total, {2}{W}{W}, is above the
    // minimum and is not raised. (Permanent X spells: issues 3655, 3855.)
    // X = 1 is the case that tells the order apart: the total {1}{W}{W} is
    // already three, so it is not raised; X added after the minimum asked four.
    [Theory]
    [InlineData(0, "{1}{W}{W}", 3)]
    [InlineData(1, "{1}{W}{W}", 3)]
    [InlineData(2, "{2}{W}{W}", 4)]
    public async Task WrathOfTheSkies_WithTrinisphere_PaysTheChosenXOrTheMinimum(int x, string total, int lands)
    {
        var alice = new Seat { Hand = ["Wrath of the Skies"], Lands = Lands(CardSubtype.Plains, 5), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Wrath of the Skies", () => true) { Xs = [x, 0] }, total, lands, checkOption: false);

        t.Find(t.Alice, "Wrath of the Skies", ZoneType.Graveyard).Should().NotBeNull("the Wrath resolved");
    }

    // Damping Sphere: "Each spell a player casts costs {1} more to cast for
    // each other spell that player has cast this turn." The count is the
    // caster's spells this turn, read before the spell being cast counts
    // (CR 601.2f), and it starts again each turn: Alice's first Bolt on her
    // turn is {R}, her second {1}{R}, and her Bolt on Bob's turn {R} again.
    [Fact]
    public async Task DampingSphere_TaxesEachOtherSpellCastThisTurn_AndResetsNextTurn()
    {
        var alice = new Seat
        {
            Hand = ["Lightning Bolt", "Lightning Bolt", "Lightning Bolt"], Lands = Lands(CardSubtype.Mountain, 4), AutoPay = true,
        };
        var bob = new Seat { Battlefield = ["Damping Sphere"] };
        var t = Build(alice, bob);
        var watch = new CostWatch(t, "Lightning Bolt", "Normal");
        var offered = new List<string>();
        t.Observe = p =>
        {
            watch.Observe(p);
            if (p.PlayerId != t.Alice.Id) return;
            var bolt = t.Alice.Zones.Hand.GetCards().FirstOrDefault(c => c.Name == "Lightning Bolt");
            var option = bolt is null ? null : p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == bolt.InstanceId && o.Kind == "Normal");
            if (option is not null) lock (offered) if (offered.Count == 0 || offered[^1] != $"{t.Facade.CurrentTurn}:{option.ManaCost}") offered.Add($"{t.Facade.CurrentTurn}:{option.ManaCost}");
        };

        await Play(t, alice, bob, 2, 0,
            new Step(true, "Lightning Bolt", () => t.Facade.CurrentTurn == 1) { Targets = ["Bob"] },
            new Step(true, "Lightning Bolt", () => t.Facade.CurrentTurn == 1 && t.Alice.Zones.Graveyard.GetCards().Any(c => c.Name == "Lightning Bolt")) { Targets = ["Bob"] },
            new Step(true, "Lightning Bolt", () => t.Facade.CurrentTurn == 2) { Targets = ["Bob"] });

        watch.Totals.Should().Equal(["{R}", "{1}{R}", "{R}"], "the mana prompt asks {1} more for each other spell Alice cast this turn");
        offered.Should().ContainInOrder(["1:{R}", "1:{1}{R}", "2:{R}"], "the cast option is priced the same way");
        LandsTapped(t.Alice).Should().Be(4, "three on her turn, one on Bob's");
        t.Bob.LifeTotal.Should().Be(11);
    }

    // X paid with mana and with life (Bond of Agony {X}{B}, "as an additional
    // cost, pay X life"): X = 1 makes the mana total {1}{B}, which Trinisphere
    // raises to {2}{B}; the life is paid as well, and not raised.
    [Fact]
    public async Task BondOfAgony_XIsOne_WithTrinisphere_CostsTwoAndB_AndOneLife()
    {
        var alice = new Seat { Hand = ["Bond of Agony"], Lands = Lands(CardSubtype.Swamp, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Bond of Agony", () => true) { Xs = [1] }, "{2}{B}", 3, checkOption: false);

        t.Alice.LifeTotal.Should().Be(19, "X = 1 is paid as 1 life (CR 119.4)");
        t.Bob.LifeTotal.Should().Be(19, "each other player loses X life");
    }

    // X paid only with life (Toxic Deluge {2}{B}): X is not mana, so the mana
    // total is the printed {2}{B}, already three under Trinisphere (#3881).
    [Fact]
    public async Task ToxicDeluge_XIsFour_WithTrinisphere_CostsTwoAndB_AndFourLife()
    {
        var alice = new Seat { Hand = ["Toxic Deluge"], Lands = Lands(CardSubtype.Swamp, 4), AutoPay = true };
        var bob = new Seat { Battlefield = ["Trinisphere"] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Toxic Deluge", () => true) { Xs = [4] }, "{2}{B}", 3, checkOption: false);

        t.Alice.LifeTotal.Should().Be(16, "X = 4 is paid as 4 life, not mana");
    }
    // A conditional reduction on the spell itself (Avatar of Woe): with ten
    // creature cards in all graveyards it costs {B}{B}.
    [Fact]
    public async Task AvatarOfWoe_WithTenCreatureCardsInGraveyards_CostsBB()
    {
        var alice = new Seat
        {
            Hand = ["Avatar of Woe"], Graveyard = [.. Enumerable.Repeat("Grizzly Bears", 6)],
            Lands = Lands(CardSubtype.Swamp, 3), AutoPay = true,
        };
        var bob = new Seat { Graveyard = [.. Enumerable.Repeat("Grizzly Bears", 4)] };

        var t = await CastAndCheckCost(alice, bob, 0,
            new Step(true, "Avatar of Woe", () => true), "{B}{B}", 2);

        t.Find(t.Alice, "Avatar of Woe", ZoneType.Battlefield).Should().NotBeNull();
    }

    [Fact]
    public async Task AvatarOfWoe_WithNineCreatureCardsInGraveyards_IsNotReduced()
    {
        var alice = new Seat
        {
            Hand = ["Avatar of Woe"], Graveyard = [.. Enumerable.Repeat("Grizzly Bears", 5)],
            Lands = Lands(CardSubtype.Swamp, 3),
        };
        var bob = new Seat { Graveyard = [.. Enumerable.Repeat("Grizzly Bears", 4)] };
        var t = Build(alice, bob);
        var avatar = new Step(true, "Avatar of Woe", () => true) { Expected = false };

        var done = await Play(t, alice, bob, 1, 0, avatar);

        done.Should().NotContain(avatar, "nine creature cards do not reduce {6}{B}{B}, and three Swamps cannot pay it");
        t.Find(t.Alice, "Avatar of Woe", ZoneType.Hand).Should().NotBeNull();
    }
}
