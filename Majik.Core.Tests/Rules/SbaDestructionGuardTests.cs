using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #4045 guard: which state-based actions are destruction. Only lethal damage
/// and deathtouch damage destroy a creature (CR 704.5g, 704.5h); toughness 0
/// or less (CR 704.5f), loyalty 0 (704.5i), the legend rule (704.5j), an
/// illegal Aura (704.5m), a saga or battle that is done (704.5s, 704.5v), and
/// tokens elsewhere put permanents into the graveyard or remove them without
/// destroying them. So indestructible (CR 702.12b) and regeneration
/// (CR 701.15) belong to the destroy checks only, and in the creature check
/// the toughness-0 case is decided before either is consulted.
/// </summary>
public class SbaDestructionGuardTests
{
    private static readonly Regex DestructionRule = new(
        @"Indestructible|RegenerationShield|DestroyIntent", RegexOptions.Compiled);

    /// <summary>The state-based checks that destroy, with the rule.</summary>
    private static readonly Dictionary<string, string> DestroyChecks = new(StringComparer.Ordinal)
    {
        ["CreatureDeathCheck.cs"] = "CR 704.5g / 704.5h: lethal or deathtouch damage",
    };

    [Fact]
    public void OnlyTheDestroyChecks_ConsultIndestructibleOrRegeneration()
    {
        var dir = Path.Combine(RepoRoot(), "Majik.Core", "Rules", "Sba", "Checks");
        var consulting = Directory.EnumerateFiles(dir, "*.cs")
            .Where(f => File.ReadLines(f).Any(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && DestructionRule.IsMatch(l)))
            .Select(Path.GetFileName)
            .ToList();

        consulting.Should().BeEquivalentTo(DestroyChecks.Keys,
            "only a state-based action that destroys is stopped by indestructible or replaced by regeneration (CR 702.12b, 701.15)");
    }

    [Fact]
    public void CreatureDeathCheck_DecidesToughnessZero_BeforeIndestructibleAndRegeneration()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Core", "Rules", "Sba", "Checks", "CreatureDeathCheck.cs"));
        foreach (var method in new[] { "TryDestroyCreature(", "TryDestroyEffectiveCreaturePermanent(" })
        {
            var start = source.IndexOf("private static bool " + method, StringComparison.Ordinal);
            start.Should().BeGreaterThan(0, $"{method} exists");
            var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
            var body = string.Join('\n', source[start..end].Split('\n')
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            var zero = body.IndexOf("return PutIntoGraveyard(", StringComparison.Ordinal);
            zero.Should().BeGreaterThan(0, $"{method} puts a toughness-0 creature into the graveyard (CR 704.5f)");
            var firstDestructionRule = DestructionRule.Matches(body).Select(m => m.Index).DefaultIfEmpty(int.MaxValue).Min();
            var firstRegeneration = body.IndexOf("Regenerated(", StringComparison.Ordinal);
            zero.Should().BeLessThan(firstDestructionRule, $"{method}: toughness 0 is not destruction, so indestructible does not apply");
            firstRegeneration.Should().BeGreaterThan(zero, $"{method}: toughness 0 is not destruction, so regeneration does not apply");
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
