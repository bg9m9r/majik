using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5315, #5344 — a sacrifice is announced by the zone service, with the move
/// (CR 701.21a), inside the one event of what is sacrificed together so that the
/// abilities of what left look back at it (CR 603.10a). A caller that builds the
/// event itself would announce it twice in a game, or outside that event. With no
/// game there is no zone service, and a sacrifice announces nothing.
/// </summary>
[Trait("Category", "Guard")]
public sealed class SacrificeAnnouncementGuardTests
{
    [Fact]
    public void OnlyTheZoneService_BuildsASacrificeEvent() =>
        // One line per use, so a second hand-built event in the zone service fails too.
        Uses(@"new PermanentSacrificedEvent\(").Should().Equal(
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
