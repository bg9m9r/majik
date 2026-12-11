using Xunit;

namespace Majik.Core.Api.Tests.Catalog;

[Trait("Category", "Guard")]
public sealed class CatalogDemandTests
{
    [Fact]
    public void DemandInputUsesRankOrderAndRejectsDuplicateCards()
    {
        using var input = new StringReader("rank\tname\ttype\n20\tFirst\n2\tSecond\tArtifact\n");
        Assert.Equal([2, 20], CatalogDemand.ReadDemand(input).Select(d => d.Rank));
        using var duplicate = new StringReader("1\tFirst\n2\tfirst\n");
        Assert.Throws<InvalidDataException>(() => CatalogDemand.ReadDemand(duplicate));
    }

    [Fact]
    public void WorkCreditsPrintedCoverageAndKeepsKnownHoldsOpen()
    {
        var node = new AbilityCatalog.NodeRow("c", "keyword", "Flying", "candidate:c", "", 3, 0, 0, "", "");
        var ranked = new HashSet<string> { "family:a", "row:b", "node:c" };
        var work = new CatalogDemand.CardWork(
            [new(1, ["family:a"], [node]), new(2, ["row:b"], [node])], [], true);

        Assert.Equal([("family:a", false, 0.5), ("row:b", false, 0.5), ("node:c", true, 1.0)], work.Credit(ranked));
        Assert.False(work.NeedsOneOff(ranked));

        var gated = work with { Gates = ["#42"] };
        Assert.All(gated.Credit(ranked), c => Assert.False(c.Completes));
        Assert.False(gated.NeedsOneOff(ranked));
        Assert.True((gated with { Gates = ["one-off: verify card"] }).NeedsOneOff(ranked));

        var opaque = node with { Kind = "effect" };
        var mixed = work with { Lines = [work.Lines[0], new(2, ["one-off:b"], [opaque])] };
        Assert.Contains(("node:c", false, 0.5), mixed.Credit(ranked));
        Assert.True(mixed.NeedsOneOff(ranked));
    }
}

[Trait("NotAGuard", "Opt-in catalog report invoked by tools/catalog.sh")]
public sealed class CatalogDemandReport
{
    [Fact]
    public void WriteWhenRequested()
    {
        var path = Environment.GetEnvironmentVariable(CatalogDemand.InputVariable);
        var output = Environment.GetEnvironmentVariable(CatalogDemand.OutputVariable);
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(output)) return;
        var deckPath = Environment.GetEnvironmentVariable(CatalogDemand.DecksVariable);
        using var input = File.OpenText(path);
        var demand = CatalogDemand.ReadDemand(input);
        var decks = string.IsNullOrWhiteSpace(deckPath) ? [] : CatalogDemand.ReadDecks(deckPath);
        var all = Environment.GetEnvironmentVariable(CatalogDemand.AllVariable) == "1";
        File.WriteAllText(output, CatalogDemand.Report(demand, decks, AbilityCatalog.Build(), AbilityCatalog.Folder(), all));
    }
}
