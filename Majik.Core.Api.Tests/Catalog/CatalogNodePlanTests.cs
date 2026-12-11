using Xunit;

namespace Majik.Core.Api.Tests.Catalog;

[Trait("Category", "Guard")]
public sealed class CatalogNodePlanTests
{
    [Fact]
    public void OrderUsesPoolFrequencyThenTargetAndKeepsGroupedReadingsTogether()
    {
        var order = CatalogNodePlan.Order([
            new("pool-one-off", ["g"], 1, 1, 0),
            new("target-one-off", ["f"], 1, 1, 1),
            new("target-tie", ["c"], 10, 8, 2),
            new("less-common", ["e"], 9, 9, 3),
            new("family", ["a", "b"], 11, 3, 0),
            new("pool-tie", ["d"], 10, 9, 1),
        ]);

        Assert.Equal(["family", "target-tie", "pool-tie", "less-common", "target-one-off", "pool-one-off"],
            order.Select(s => s.Id));
        var curve = CatalogNodePlan.Coverage([
            new(["a", "b"], true, false),
            new(["c"], true, true),
            new([], false, false),
            new(["f"], true, false),
        ], [[0, 1], [0, 3]], order);

        Assert.Equal(new(0, 1, 0, 0), curve[0]);
        Assert.Equal(new(2, 2, 1, 0), curve[1]);
        Assert.Equal(new(3, 2, 1, 0), curve[2]);
        Assert.Equal(new(7, 3, 2, 1), curve[^1]);
    }
}
