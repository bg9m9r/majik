using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #4118 — a spell's mana value on the stack counts each X as announced
/// (CR 202.3e): {X}{X} with X = 1 is 2. It is computed in one place,
/// <see cref="Majik.Core.Rules.SpellManaValue"/>. This scan fails on any other
/// engine source that reads <c>PendingCastX</c> within four lines of a
/// <c>.TotalValue</c> mana value: such code adds X once, whatever the number
/// of X symbols.
/// </summary>
[Trait("Category", "Guard")]
public sealed class SpellManaValueScanTests
{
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
                if (!lines[i].Contains("PendingCastX", StringComparison.Ordinal)) continue;
                var window = lines.Skip(Math.Max(0, i - 4)).Take(9);
                if (window.Any(l => l.Contains(".TotalValue", StringComparison.Ordinal))) offenders.Add($"{rel}:{i + 1}");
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
