using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4867 — a land is played in one place (<c>LandPlay</c>), which judges the
/// play (CR 116.2a, 305) and commits it. Code that uses up a land play anywhere
/// else is a second way to play a land, with a second set of rules.
/// </summary>
[Trait("Category", "Guard")]
public sealed class LandPlayGuardTests
{
    [Fact]
    public void OnlyLandPlay_UsesUpALandPlay()
    {
        var root = RepoRoot();
        var uses = new Regex(@"\.RecordLandPlayed\b");
        var found = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.Server" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(path => File.ReadLines(path).Any(line => !line.TrimStart().StartsWith("//") && uses.IsMatch(line)))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));

        found.Should().Equal("Majik.Core/Game/LandPlay.cs");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
