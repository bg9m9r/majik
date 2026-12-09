using FluentAssertions;
using Majik.Core.Costs;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>#4616 — a cast pays a cost that can take a permanent off the
/// battlefield after the mana (CR 601.2g-h). A new one must say so, or it is
/// paid first and its permanent can no longer be tapped for the same spell.</summary>
[Trait("Category", "Guard")]
public class RemovesPermanentCostGuardTests
{
    [Fact]
    public void EverySacrificeAndReturnAdditionalCost_IsMarked()
    {
        var unmarked = typeof(IAdditionalCost).Assembly.GetTypes()
            .Where(t => t is { IsClass: true } && typeof(IAdditionalCost).IsAssignableFrom(t))
            .Where(t => new[] { "Sacrifice", "Return", "Bargain" }.Any(w => t.Name.Contains(w, StringComparison.Ordinal)))
            .Where(t => !typeof(IRemovesPermanentCost).IsAssignableFrom(t))
            .Select(t => t.Name);

        unmarked.Should().BeEmpty();
    }
}
