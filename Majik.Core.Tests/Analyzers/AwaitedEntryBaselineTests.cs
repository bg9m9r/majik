using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

[Trait("Category", "Guard")]
public sealed class AwaitedEntryBaselineTests
{
    private const string File = "Majik.Core.Analyzers/awaited-entry-sites.tsv";

    [Fact]
    public void NewSitesCannotBeAdded()
    {
        var rows = Ratchet.Rows(Ratchet.Working.Read(File)).ToArray();
        rows.Should().OnlyContain(row => row.Length == 3
            && (row[1] == "#5517" || row[1] == "#5518" || row[1] == "#5519")
            && !string.IsNullOrWhiteSpace(row[2]));
        var previous = Ratchet.Base?.Read(File);
        if (previous is null) return; // Initial seed.
        rows.Select(row => row[0]).Should().BeSubsetOf(Ratchet.Rows(previous).Select(row => row[0]));
    }
}
