using System.Runtime.CompilerServices;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Keywords;

// A card may use the shared presence gate or the MaxSpeedDef frame. A factory's
// direct speed predicate on a callback would grant a different set of abilities
// to the offer, triggers, the layer pass and copies.
[Trait("Category", "Guard")]
public sealed class SpeedAbilityGuardTests
{
    [Fact]
    public void FactoriesDoNotImplementMaxSpeedAbilityPresence()
    {
        var factories = Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories");
        Directory.EnumerateFiles(factories, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                var lines = File.ReadLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal));
                return lines.Any(line => line.Contains("HasMaxSpeed", StringComparison.Ordinal)
                    || line.Contains("Speed == 4", StringComparison.Ordinal));
            })
            .Select(Path.GetFileName).Should().BeEmpty("CR 702.178: ability presence is shared by all kinds of abilities");
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
