using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Combat;
using Xunit;

namespace Majik.Core.Tests.Combat;

/// <summary>
/// #4192, #4606 — the game owns its combat (<see cref="CombatState"/>,
/// <c>Game.Combat</c>) and <see cref="CombatFlow"/> runs it. The second
/// combat that no game built (a manager with its own combat object and its
/// own damage assignment) is deleted and does not come back: a test passed
/// against it proved nothing about a game.
/// </summary>
[Trait("Category", "Guard")]
public sealed class LegacyCombatGuardTests
{
    private static readonly string[] DeletedTypes =
        ["CombatManager", "CombatDamageAssigner", "LegacyCombatStage", "CombatStartedEvent"];

    [Fact]
    public void NoCodeNamesTheDeletedCombatClasses()
    {
        var names = new Regex(@"\b(?:" + string.Join("|", DeletedTypes) + @")\b");
        var root = RepoRoot();
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !InBuildOutput(Path.GetRelativePath(root, f)))
            .Where(f => !string.Equals(Path.GetFileName(f), nameof(LegacyCombatGuardTests) + ".cs", StringComparison.Ordinal))
            .ToList();
        var naming = files
            .Where(f => names.IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

        files.Count.Should().BeGreaterThan(1000, "the guard reads the production and test code of the repository");
        naming.Should().BeEmpty(
            "combat is the game's (Game.Combat, CombatState) and CombatFlow runs it: ask CombatStatus or " +
            "GameContext.Combat, and start a test in combat with LiveAttack");
    }

    [Fact]
    public void TheEngineHasOneCombat()
    {
        var engine = typeof(CombatState).Assembly;
        var types = DeletedTypes.Append("Combat")
            .SelectMany(n => new[] { "Majik.Core.Combat." + n, "Majik.Core.Domain.DomainEvents." + n })
            .Where(n => engine.GetType(n) is not null)
            .ToList();

        types.Should().BeEmpty("the game's combat is CombatState; there is no second combat object");
    }

    private static bool InBuildOutput(string relative)
    {
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(p => p is "bin" or "obj" or ".git" or "node_modules");
    }

    private static string RepoRoot([CallerFilePath] string here = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(here)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test source");
    }
}
