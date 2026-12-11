using System.Globalization;
using Xunit;

namespace Majik.Core.Api.Tests.Catalog;

[Trait("Category", "Guard")]
public sealed class CatalogDemandTests
{
    [Fact]
    public void Forecast_UsesRankedInputAndCountsUnfinishedCardsInEveryDeckTheyAppearIn()
    {
        using var input = new StringReader("rank\tname\ttype\n20\tGrizzly Bears\n2\tSol Ring\tArtifact\n1\tIsland\n10\tExample, the Unbuilt\tLegendary Creature — Human\n");
        var demand = CatalogDemand.ReadDemand(input);
        Assert.Equal([1, 2, 10, 20], demand.Select(d => d.Rank));
        var decks = new CatalogDemand.Deck[]
        {
            new("First", "TST", "2026-12-01", ["Example, the Unbuilt"], ["Sol Ring", "Island", "Example, the Unbuilt"]),
            new("Second", "TST", "2026-12-02", ["Example, the Unbuilt"], ["Sol Ring", "Grizzly Bears"]),
        };
        var report = CatalogDemand.Report(demand, decks, AbilityCatalog.Build(), AbilityCatalog.Folder());

        Assert.Contains("| Commander top 100 | 3 |", report);
        Assert.Contains("| Legendary creatures top 100 | 1 | 0 | 0 | 1 | 0 |", report);
        Assert.Contains("| Target decks (2) | 3 |", report);
        Assert.Contains("| First | TST | 2026-12-01 | Example, the Unbuilt | 2 | 1 |", report);
        Assert.Contains("| 10 | Example, the Unbuilt | Card absent from the embedded pool. | one-off: add card to pool |", report);
    }

    [Fact]
    public void Work_GivesCreditForJointBlockersAndTracksAlternativeWaysToFinishALine()
    {
        var ranked = new HashSet<string> { "family:a", "row:b", "node:c", "node:d" };
        var work = new CatalogDemand.CardWork(
            [new(1, ["family:a"], ["node:c", "node:d"]), new(2, ["row:b"], ["node:d"])], [], true);

        Assert.Equal(
            [("family:a", false, 0.5), ("row:b", false, 0.5), ("node:c", false, 0.5), ("node:d", false, 0.5)],
            work.Credit(ranked));
        Assert.False(work.CoveredBy(new HashSet<string> { "node:d" }));
        Assert.True(work.CoveredBy(new HashSet<string> { "family:a", "node:d" }));
        Assert.False(work.NeedsOneOff(ranked));

        var gated = work with { Gates = ["#42"] };
        Assert.All(gated.Credit(ranked), c => Assert.Equal(1.0 / 3, c.Share));
        Assert.False(gated.CoveredBy(ranked));
        Assert.False(gated.NeedsOneOff(ranked));
        Assert.True((gated with { Gates = ["one-off: verify card"] }).NeedsOneOff(ranked));
        var sole = new CatalogDemand.CardWork([new(1, ["family:a"], ["node:c", "node:d"])], [], false);
        Assert.Contains(("family:a", true, 1.0), sole.Credit(ranked));
        Assert.Empty(sole.Credit(ranked, new HashSet<string> { "family:a" }));
        Assert.Contains(("node:d", true, 1.0), work.Credit(ranked, new HashSet<string> { "family:a" }));
    }

    [Fact]
    public void Report_IsWrittenWhenAsked()
    {
        var path = Environment.GetEnvironmentVariable(CatalogDemand.InputVariable);
        if (string.IsNullOrWhiteSpace(path)) return;
        var deckPath = Environment.GetEnvironmentVariable(CatalogDemand.DecksVariable);
        var output = Environment.GetEnvironmentVariable(CatalogDemand.OutputVariable)
            ?? throw new InvalidOperationException("The demand report needs an output path.");
        using var input = File.OpenText(path);
        var demand = CatalogDemand.ReadDemand(input);
        var decks = string.IsNullOrWhiteSpace(deckPath) ? [] : CatalogDemand.ReadDecks(deckPath);
        var top = int.Parse(Environment.GetEnvironmentVariable(CatalogPilotSnapshot.TopVariable) ?? "1000", CultureInfo.InvariantCulture);
        if (top < 1) throw new InvalidDataException("The planning cohort must contain at least one card.");
        var pilotDirectory = Environment.GetEnvironmentVariable(CatalogPilotSnapshot.DirectoryVariable);
        var pilot = string.IsNullOrEmpty(pilotDirectory) ? null : CatalogPilotSnapshot.Read(
            Environment.GetEnvironmentVariable(CatalogPilotSnapshot.RevisionVariable)!,
            File.ReadLines(Path.Combine(pilotDirectory, "part1-lines.tsv")),
            File.ReadLines(Path.Combine(pilotDirectory, "unread.tsv")));
        File.WriteAllText(output, CatalogDemand.Report(demand, decks, AbilityCatalog.Build(), AbilityCatalog.Folder(), top, pilot));
    }
}
