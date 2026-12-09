using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #5299 — one targetability predicate. Whether a permanent or player can be
/// targeted (shroud, CR 702.18a; hexproof, 702.11b-c; hexproof from a quality,
/// 702.11d; protection, 702.16b) is <c>Majik.Core.Rules.Targetability</c>'s
/// question alone. This guard fails when engine, API or bot code reads hexproof
/// or shroud itself (a keyword test for "Hexproof", "Hexproof from ..." or
/// "Shroud", or the player registry's hexproof and shroud), and when the old
/// creature-only checker comes back.
/// </summary>
[Trait("Category", "Guard")]
public class TargetabilityGuardTests(ITestOutputHelper output)
{
    private static readonly Regex Read = new(
        @"PlayerStaticAbilities\.(HasHexproof|HasShroud|HexproofFromQualities)\("
        + @"|\.HasHexproof\b|\.HasShroud\b"
        + @"|\b(HasEffectiveKeyword|HasKeyword|Has|Contains|HasAbility)\(\s*\$?""(Hexproof|Shroud)");

    /// <summary>The predicate, the registry it reads and the player's own
    /// properties over that registry.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        "Majik.Core/Rules/Targetability.cs",
        "Majik.Core/Rules/PlayerStaticAbilities.cs",
        "Majik.Core/Players/Player.cs",
    };

    private static string Root([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    [Fact]
    public void HexproofAndShroud_AreReadOnlyByTheOnePredicate()
    {
        var root = Root();
        var found = new List<string>();
        foreach (var project in new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (Allowed.Contains(rel)) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                if (Read.IsMatch(lines[i])) found.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
            }
        }

        foreach (var f in found) output.WriteLine(f);
        found.Should().BeEmpty(
            "whether something can be targeted is Targetability.CanTarget / RefusalOf (#5299): ask it, do not read hexproof or shroud");
    }

    [Fact]
    public void TheCreatureOnlyChecker_IsGone()
    {
        typeof(Majik.Core.Rules.Targetability).Assembly.GetType("Majik.Core.Rules.TargetLegality")
            .Should().BeNull("Rules.TargetLegality.CanBeTargetedBy was a second targetability check (#5299)");
    }
}
