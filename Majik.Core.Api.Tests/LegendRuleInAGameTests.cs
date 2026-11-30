using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Rules.Sba.Checks;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3920 — the legend rule in a real game (CR 704.5j): a player who controls
/// two legendary permanents with the same name chooses one to keep, and the
/// other goes to the graveyard as a state-based action (not a sacrifice, not
/// a destruction). Each test keeps each of the two in turn, so a rule that
/// kept a fixed one fails one of them.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>Records every legend-rule prompt (CR 704.5j) a table asks.</summary>
    private static List<PromptDto> WatchLegendRule(Table t)
    {
        var asked = new List<PromptDto>();
        t.Observe = p =>
        {
            if (p.Label?.StartsWith("Legend rule") == true) lock (asked) asked.Add(p);
        };
        return asked;
    }

    /// <summary>A placed Thalia and a cast one, with Blood Artist watching:
    /// the kept one stays, the other dies once (one Blood Artist trigger).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Thalia_TheControllerKeepsTheOneTheyChoose(bool keepCast)
    {
        var alice = new Seat
        {
            Hand = ["Thalia, Guardian of Thraben"],
            Battlefield = ["Thalia, Guardian of Thraben", "Blood Artist"],
            Lands = Lands(CardSubtype.Plains, 2),
        };
        var t = Build(alice, new Seat());
        var asked = WatchLegendRule(t);
        var placed = t.Find(t.Alice, "Thalia, Guardian of Thraben", ZoneType.Battlefield)!;
        var cast = t.Find(t.Alice, "Thalia, Guardian of Thraben", ZoneType.Hand)!;
        var (kept, gone) = keepCast ? (cast, placed) : (placed, cast);
        t.PickIds.Add(kept.InstanceId);

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Thalia, Guardian of Thraben", () => true));

        asked.Should().ContainSingle("CR 704.5j — Alice is asked which Thalia to keep")
            .Which.Candidates!.Select(c => c.InstanceId).Should().BeEquivalentTo(new[] { placed.InstanceId, cast.InstanceId });
        kept.Zone.Should().Be(ZoneType.Battlefield, "the chosen Thalia stays");
        gone.Zone.Should().Be(ZoneType.Graveyard, "the other is put into the graveyard");
        t.Bob.LifeTotal.Should().Be(19, "the other Thalia died once, so Blood Artist triggered once");
    }

    /// <summary>Yawgmoth (four in the Yawgmoth deck): a second one cast to
    /// replace the first, kept or not as the player chooses.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Yawgmoth_TheControllerKeepsTheOneTheyChoose(bool keepCast)
    {
        var alice = new Seat
        {
            Hand = ["Yawgmoth, Thran Physician"],
            Battlefield = ["Yawgmoth, Thran Physician"],
            Lands = Lands(CardSubtype.Swamp, 4),
        };
        var t = Build(alice, new Seat());
        var asked = WatchLegendRule(t);
        var placed = t.Find(t.Alice, "Yawgmoth, Thran Physician", ZoneType.Battlefield)!;
        var cast = t.Find(t.Alice, "Yawgmoth, Thran Physician", ZoneType.Hand)!;
        var (kept, gone) = keepCast ? (cast, placed) : (placed, cast);
        t.PickIds.Add(kept.InstanceId);

        await Play(t, alice, new Seat(), 1, 0, new Step(true, "Yawgmoth, Thran Physician", () => true));

        asked.Should().ContainSingle();
        kept.Zone.Should().Be(ZoneType.Battlefield);
        gone.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>A legendary planeswalker follows the legend rule (the
    /// planeswalker uniqueness rule is gone). The used Liliana has 1 loyalty
    /// left and the new one 3: the player can keep either, and the default
    /// answer (the first offered) is the one with more loyalty.</summary>
    [Theory]
    [InlineData("cast")]
    [InlineData("used")]
    [InlineData("default")]
    public async Task LilianaOfTheVeil_ALegendaryPlaneswalker_IsKeptByChoice(string keep)
    {
        var alice = new Seat
        {
            Hand = ["Liliana of the Veil"],
            Battlefield = ["Liliana of the Veil", "Memnite"],
            Lands = Lands(CardSubtype.Swamp, 3),
        };
        var bob = new Seat { Battlefield = ["Llanowar Elves"] };
        var t = Build(alice, bob);
        var asked = WatchLegendRule(t);
        var used = t.Find(t.Alice, "Liliana of the Veil", ZoneType.Battlefield)!;
        var cast = t.Find(t.Alice, "Liliana of the Veil", ZoneType.Hand)!;
        if (keep == "cast") t.PickIds.Add(cast.InstanceId);
        if (keep == "used") t.PickIds.Add(used.InstanceId);
        var (kept, gone) = keep == "used" ? (used, cast) : (cast, used);

        await Play(t, alice, bob, 1, 0,
            new Step(true, "Liliana of the Veil", () => true)
            { Activate = true, Loyalty = true, Ability = 1, From = ZoneType.Battlefield, Targets = ["Bob"] },
            new Step(true, "Liliana of the Veil", () => ((Planeswalker)used).Loyalty == 1));

        asked.Should().ContainSingle();
        asked[0].Candidates![0].InstanceId.Should().Be(cast.InstanceId, "the Liliana with more loyalty is offered first");
        kept.Zone.Should().Be(ZoneType.Battlefield);
        gone.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>Two different legends, and the same legend under two
    /// controllers, are not asked about (CR 704.5j: same name, same controller).</summary>
    [Fact]
    public async Task DifferentNamesOrDifferentControllers_AreNotAsked()
    {
        var alice = new Seat
        {
            Hand = ["Thalia, Guardian of Thraben"],
            Battlefield = ["Thalia, Heretic Cathar"],
            Lands = Lands(CardSubtype.Plains, 2),
        };
        var bob = new Seat { Battlefield = ["Thalia, Guardian of Thraben"] };
        var t = Build(alice, bob);
        var asked = WatchLegendRule(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Thalia, Guardian of Thraben", () => true));

        asked.Should().BeEmpty();
        t.Find(t.Alice, "Thalia, Guardian of Thraben", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Alice, "Thalia, Heretic Cathar", ZoneType.Battlefield).Should().NotBeNull();
        t.Find(t.Bob, "Thalia, Guardian of Thraben", ZoneType.Battlefield).Should().NotBeNull();
    }

    /// <summary>The prompt text the client shows (a PickOne choice).</summary>
    [Fact]
    public void TheLegendRulePrompt_NamesTheLegend() =>
        LegendRuleCheck.Question("Thalia, Guardian of Thraben").Should().StartWith("Legend rule: choose the Thalia, Guardian of Thraben to keep");
}
