using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests.LayerMatrix;

/// <summary>
/// #4583 — the matrix is the measure of the layer engine (structural step 6): the
/// number of expected failures is checked in, and only falls.
/// </summary>
[Trait("Category", "LayerMatrix")]
public sealed class LayerMatrixCeilingTests
{
    /// <summary>The expected-failure markers in the matrix. Lower it in the change that
    /// removes a marker. It is never raised for an engine change that breaks a cell;
    /// only a new cell that records a defect the matrix did not measure before may add
    /// to it.</summary>
    private const int Ceiling = 40;

    [Fact]
    public void TheExpectedFailureCount_IsTheCheckedInCeiling()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "Majik.Core.Api.Tests", "LayerMatrix"), "*.cs")
            .Where(f => Path.GetFileName(f) != nameof(LayerMatrixCeilingTests) + ".cs")
            .Select(File.ReadAllText)
            .ToList();
        int Count(string pattern) => sources.Sum(s => Regex.Matches(s, pattern).Count);

        var markers = Count(@"ExpectedFailure\.Because\(");

        Count(@"ExpectedFailure\.Because\(LayerIssues\.\w+,").Should().Be(markers, "every marker names its issue in LayerIssues");
        markers.Should().Be(Ceiling,
            "the matrix's expected failures only shrink: a fix removes its marker and lowers the ceiling");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test binaries");
    }
}
