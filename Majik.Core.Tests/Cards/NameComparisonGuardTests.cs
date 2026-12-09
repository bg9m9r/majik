using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #5193 guard — a face-down permanent has no name (CR 708.2a), and an object
/// with no name shares a name with none (CR 201.2a). So two objects' names are
/// compared only by <c>CardNames.Shared</c> (and grouped by the legend rule,
/// which leaves the nameless out).
/// </summary>
[Trait("Category", "Guard")]
public class NameComparisonGuardTests
{
    private static readonly string[] Readers = ["CardNames.cs", "LegendRuleCheck.cs", "Permanent.cs"];

    [Fact]
    public void OnlyTheOneComparison_ReadsAnEffectiveName()
    {
        var reading = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" }
            .SelectMany(SourceFiles)
            .Where(f => Regex.IsMatch(
                Regex.Replace(File.ReadAllText(f), @"//[^\n]*", string.Empty), @"\bGetEffectiveName\s*\("))
            .Select(f => Path.GetFileName(f));

        reading.Should().BeSubsetOf(Readers,
            "compare two objects' names with CardNames.Shared, which knows a nameless object matches nothing");
    }

    private static IEnumerable<string> SourceFiles(string project)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Majik.sln")))
            directory = directory.Parent;
        directory.Should().NotBeNull("the test runs inside the repository");
        var root = Path.Combine(directory!.FullName, project);
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
    }
}
