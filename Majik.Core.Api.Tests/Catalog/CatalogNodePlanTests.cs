using Xunit;

namespace Majik.Core.Api.Tests.Catalog;

[Trait("Category", "Guard")]
public sealed class CatalogNodePlanTests
{
    [Fact]
    public void MostCommon_PutsPoolDemandFirstAndTargetOneOffsBeforeTheTail()
    {
        var units = new CatalogNodePlan.Priority[]
        {
            new("pool-one-off", 1, 0, 1, false),
            new("target-one-off", 1, 1, 1, false),
            new("high-target", 2, 2, 15, true),
            new("pool-leader", 3, 0, 3, true),
            new("tie-broken-by-target", 2, 1, 100, true),
        };

        Assert.Equal(["pool-leader", "high-target", "tie-broken-by-target", "target-one-off", "pool-one-off"],
            CatalogNodePlan.MostCommon(units).Select(u => u.Id));
    }

    [Fact]
    public void Greedy_CreditsJointBlockersAndDeckFirstLeavesKnownHoldsOpen()
    {
        var needs = new CatalogSetCoverage.Need[]
        {
            new(["shared", "z"], 3, false),
            new(["shared", "y"], 3, false),
            new(["solo"], 1, false),
            new(["held"], 1, true),
            new([], 0, false),
        };
        int[][] decks = [[0, 1], [2], [3]];

        var greedy = CatalogSetCoverage.Greedy(needs, decks);
        Assert.Equal("shared", greedy.Steps[0].Unit);
        Assert.Equal((1, 0, 0), greedy.At(1));
        Assert.Equal((4, 3, 2), greedy.At(greedy.Steps.Count));

        var (deckFirst, focused) = CatalogSetCoverage.DeckFirst(needs, decks);
        Assert.Equal("solo", deckFirst.Steps[0].Unit);
        Assert.Equal((2, 1, 1), deckFirst.At(1));
        Assert.Equal([4, 1, -1], deckFirst.DeckCompletedAt);
        Assert.Equal(1, focused[^1].HeldCards);
        Assert.Equal(greedy.At(greedy.Steps.Count), deckFirst.At(deckFirst.Steps.Count));

        var switched = CatalogSetCoverage.Greedy(needs, decks, ["solo"]);
        Assert.Equal(["solo", "shared"], switched.Steps.Take(2).Select(s => s.Unit));
    }

    [Fact]
    public void FrozenPilot_RequiresExactTextAndDoesNotTreatAMixedKeyAsPassed()
    {
        var pilot = CatalogPilotSnapshot.Read("fixture",
            ["header", "One\t1\tCreature\tTap.\tgood", "Two\t2\tLand\tTap.\tbad",
                "Three\t2\tLand\tTap.\tmixed", "Four\t2\tLand\tTap.\tmixed"],
            ["header", "bad\t1\tReader refused\t#50", "mixed\t1\tReader refused\t#51"]);

        Assert.True(pilot.Find(new("One", 1, "Tap.", default))!.RoundTripped);
        Assert.Null(pilot.Find(new("One", 1, "Draw.", default)));
        Assert.Equal(["#50"], pilot.Find(new("Two", 2, "Tap.", default))!.Issues);
        Assert.False(pilot.Find(new("Three", 2, "Tap.", default))!.RoundTripped);
        Assert.Empty(pilot.Find(new("Three", 2, "Tap.", default))!.Issues);
    }
}
