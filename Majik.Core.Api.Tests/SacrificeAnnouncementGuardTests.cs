using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5315, #5344 — a sacrifice is announced by the zone service, with the move
/// (CR 701.21a), inside the one event of what is sacrificed together so that the
/// abilities of what left look back at it (CR 603.10a). A caller that builds the
/// event itself would announce it twice in a game, or outside that event: the
/// only other places are the fallbacks for a position with no game, which have
/// no zone service to do it.
/// </summary>
[Trait("Category", "Guard")]
public sealed class SacrificeAnnouncementGuardTests
{
    [Fact]
    public void OnlyTheZoneService_AndTheNoGameFallbacks_BuildASacrificeEvent() =>
        // One line per use, so a second hand-built event in an allowed file fails too.
        Uses(@"new PermanentSacrificedEvent\(").Should().Equal(
            "Majik.Core/Costs/AdditionalCost.cs",
            "Majik.Core/Costs/SacrificeCostHelper.cs",
            "Majik.Core/Costs/SacrificeSelfCost.cs",
            "Majik.Core/Primitives/Fx.cs",
            "Majik.Core/Services/ZoneService.Simultaneous.cs");

    private static IEnumerable<string> Uses(string pattern)
    {
        var root = RepoRoot();
        var uses = new Regex(pattern);
        return new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.Server" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(path => File.ReadLines(path)
                .Where(line => !line.TrimStart().StartsWith("//") && uses.IsMatch(line))
                .Select(_ => Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
