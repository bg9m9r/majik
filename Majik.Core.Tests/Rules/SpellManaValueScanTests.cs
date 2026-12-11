using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #4118 — a spell's mana value on the stack counts each X as announced
/// (CR 202.3e): {X}{X} with X = 1 is 2. It is computed in one place,
/// <see cref="Majik.Core.Rules.SpellManaValue"/>. A guard also bans the legacy
/// card stamp and mutable activation setter.
/// </summary>
[Trait("Category", "Guard")]
public sealed class SpellManaValueScanTests
{
    [Fact]
    public void AnnouncedXCannotBeWrittenToACardOrPrintedAbility()
    {
        typeof(Majik.Core.Abilities.ActivatedAbility).GetProperty("ChosenX",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).Should().BeNull(
            "a printed ability cannot own or expose an activation choice");
        var core = CoreRoot();
        var offenders = Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(core, file).StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !Path.GetRelativePath(core, file).StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(file => File.ReadLines(file).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)
                && (line.Contains("PendingCastX", StringComparison.Ordinal) || line.Contains("MadnessCastX", StringComparison.Ordinal)
                    || line.Contains("SetChosenX(", StringComparison.Ordinal))))
            .Select(file => Path.GetRelativePath(core, file));
        offenders.Should().BeEmpty("only a proposal or a stack object owns the announced choice");
    }

    [Fact]
    public void OnlySpellManaValue_AddsTheAnnouncedXToAManaValue()
    {
        var root = CoreRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.StartsWith("bin/", StringComparison.Ordinal) || rel.StartsWith("obj/", StringComparison.Ordinal)) continue;
            if (rel == "Rules/SpellManaValue.cs") continue;
            var lines = File.ReadAllLines(file).Select(l => l.TrimStart().StartsWith("//", StringComparison.Ordinal) ? "" : l).ToArray();
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("XSymbols", StringComparison.Ordinal)
                    && lines[i].Contains(".TotalValue", StringComparison.Ordinal))
                    offenders.Add($"{rel}:{i + 1}");
            }
        }
        offenders.Should().BeEmpty("a spell's mana value with X is SpellManaValue.Of (CR 202.3e)");
    }

    private static string CoreRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "Majik.Core");
    }
}
