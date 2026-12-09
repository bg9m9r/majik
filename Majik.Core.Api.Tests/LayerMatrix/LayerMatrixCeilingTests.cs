using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4583 — the matrix is the measure of the layer engine (structural step 6): the
/// number of expected failures only falls.
/// </summary>
[Trait("Category", "LayerMatrix")]
[Trait("Category", "Guard")]
public sealed class LayerMatrixCeilingTests
{
    private const string Folder = "Majik.Core.Api.Tests/LayerMatrix";
    private const string Marker = @"ExpectedFailure\.Because\(";

    /// <summary>The expected-failure markers in the matrix, against their
    /// number on main (#4869: no number is checked in, so two fixes never meet
    /// on a line). A fix removes its marker. The number is never raised for an
    /// engine change that breaks a cell; a new cell that records a defect the
    /// matrix did not measure before is a row in <c>ratchet-growth.tsv</c>.</summary>
    [Fact]
    public void TheExpectedFailureCount_OnlyFalls()
    {
        Count(Ratchet.Working, Marker + @"LayerIssues\.\w+,").Should().Be(Count(Ratchet.Working, Marker),
            "every marker names its issue in LayerIssues");
        Ratchet.Rises("layer-matrix", tree => new Dictionary<string, int> { ["expected failures"] = Count(tree, Marker) })
            .Should().BeEmpty("the matrix's expected failures only shrink: a fix removes its marker");
    }

    private static int Count(Ratchet.ITree tree, string pattern) =>
        tree.Files(Folder)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal)
                        && !f.EndsWith("/" + nameof(LayerMatrixCeilingTests) + ".cs", StringComparison.Ordinal))
            .Sum(f => Regex.Matches(tree.Read(f) ?? string.Empty, pattern).Count);
}
