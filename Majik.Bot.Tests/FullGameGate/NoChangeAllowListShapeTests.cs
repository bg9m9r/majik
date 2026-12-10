using FluentAssertions;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #4334: the no-change allow list stays one entry per line, sorted, with an
/// issue per entry (a legitimate no-op is the only entry without one), so PRs
/// that add or remove different entries merge without conflict.
/// </summary>
[Trait("Category", "Guard")]
public sealed class NoChangeAllowListShapeTests
{
    [Fact]
    public void Entries_AreSorted_AndEachNamesAnIssueUnlessALegitimateNoOp()
    {
        var keys = NoChangeAllowList.Entries.Keys.ToList();
        keys.Should().Equal(keys.OrderBy(k => k, StringComparer.Ordinal));
        NoChangeAllowList.Entries
            .Where(e => e.Value.Category != NoChangeCategory.LegitimateNoOp && e.Value.Issue is null)
            .Select(e => e.Key).Should().BeEmpty("each entry names its issue");
    }
}
