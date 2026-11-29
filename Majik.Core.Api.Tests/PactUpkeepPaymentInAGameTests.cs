using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// The Pact class in a real game: "At the beginning of your next upkeep, pay
/// {cost}. If you don't, you lose the game." (CR 603.7 delayed trigger, CR
/// 104.3c, CR 605.3a: a player asked to pay mana may activate mana abilities).
/// Every implemented Pact is cast on Alice's turn 1 with enough untapped lands
/// to pay at her turn-3 upkeep: she is asked, pays from her lands and stays in
/// the game; when she declines, she loses.
/// </summary>
public sealed class PactUpkeepPaymentInAGameTests
{
    public static TheoryData<string, string[], string> Pacts => new()
    {
        { "Summoner's Pact", ["Forest", "Forest", "Forest", "Forest"], "{2}{G}{G}" },
        { "Slaughter Pact", ["Swamp", "Swamp", "Swamp"], "{2}{B}" },
        { "Pact of the Titan", ["Mountain", "Mountain", "Mountain", "Mountain", "Mountain"], "{4}{R}" },
        { "Pact of Negation", ["Island", "Island", "Island", "Island", "Island", "Mountain"], "{3}{U}{U}" },
    };

    private static async Task<(LiveTable T, List<string> Questions)> Play(string pact, string[] lands, bool pay)
    {
        var aliceHand = pact == "Pact of Negation" ? new[] { pact, "Shock" } : new[] { pact };
        var t = LiveTable.Create(
            new Seat(Hand: aliceHand, Battlefield: lands, Library: ["Grizzly Bears", "Ornithopter"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var questions = new List<string>();
        t.YesNoAnswer = p =>
        {
            var q = p.YesNoView?.Question ?? p.Label ?? "";
            lock (questions) questions.Add(q);
            return !q.Contains("lose the game", StringComparison.OrdinalIgnoreCase) || pay;
        };
        var cast = false;
        await t.RunAsync(p =>
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.Facade.CurrentTurn != 1) return null;
            if (pact == "Pact of Negation")
            {
                // Shock first, then Pact of Negation countering it.
                if (t.StackCount == 0 && t.Alice.Zones.Hand.GetCards().Any(c => c.Name == "Shock"))
                    return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Shock"));
                if (t.StackCount == 1)
                {
                    if (t.Facade.LiveStack.TopEntryId is { } top) t.PreferTargets.Add(top);
                    cast = true;
                    return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, pact));
                }
                return null;
            }
            if (t.StackCount > 0) return null;
            if (pact == "Slaughter Pact") t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
            cast = true;
            return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, pact));
        }, maxTurns: 3);
        t.Problems.Should().BeEmpty();
        cast.Should().BeTrue($"{pact} was cast");
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == pact, "it resolved");
        return (t, questions);
    }

    [Theory(Skip = "#3952: a cost paid during resolution is checked against floating mana only")]
    [MemberData(nameof(Pacts))]
    public async Task APactsUpkeepCost_IsPaidFromLands_AndItsCasterStaysInTheGame(string pact, string[] lands, string cost)
    {
        var (t, questions) = await Play(pact, lands, pay: true);

        questions.Should().Contain(q => q.Contains(cost), $"Alice is asked to pay {cost} at her next upkeep");
        t.Alice.HasLost.Should().BeFalse($"she paid {cost} (CR 605.3a: from her untapped lands)");
        t.Facade.CurrentTurn.Should().BeGreaterThanOrEqualTo(3, "her next upkeep came");
    }

    [Theory(Skip = "#3952: a cost paid during resolution is checked against floating mana only")]
    [MemberData(nameof(Pacts))]
    public async Task APactsUpkeepCost_Declined_LosesTheGame(string pact, string[] lands, string cost)
    {
        var (t, questions) = await Play(pact, lands, pay: false);

        questions.Should().Contain(q => q.Contains(cost));
        t.Alice.HasLost.Should().BeTrue("she did not pay, so she loses the game (CR 104.3c)");
    }

    [Fact]
    public async Task SummonersPact_FindsOnlyAGreenCreatureCard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Summoner's Pact"], Battlefield: ["Forest"], Library: ["Ornithopter", "Grizzly Bears", "Lightning Bolt"]),
            new Seat());
        var offered = new List<string>();
        var cast = false;
        await t.RunAsync(p =>
        {
            if (cast || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Summoner's Pact"));
        }, maxTurns: 1);
        foreach (var p in t.Prompts.Where(p => p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand))))
            offered.AddRange((p.Candidates ?? p.LibraryView ?? Array.Empty<CardSnapshotDto>()).Select(c => c.Name));

        t.Problems.Should().BeEmpty();
        offered.Distinct().Should().Equal(new[] { "Grizzly Bears" }, "only a green creature card is offered");
        t.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Contain("Grizzly Bears");
    }
}
