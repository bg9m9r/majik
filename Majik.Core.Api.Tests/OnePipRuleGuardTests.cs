using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3718 — one rule pays a hybrid pip for spells and abilities alike:
/// <see cref="Majik.Core.ValueObjects.ManaCost.HybridResolutions"/>, which the
/// floating pool, auto-pay, named sources and the legal-action search all
/// read (CR 107.4e). Payment code that reads a cost's hybrid pips itself
/// makes a second rule that can disagree (before #3718 the pool ignored them
/// and auto-pay refused them). Every other read is listed here with its reason.
/// </summary>
public sealed class OnePipRuleGuardTests
{
    private static readonly Dictionary<string, (int Count, string Reason)> Allowed = new()
    {
        ["Majik.Core/ValueObjects/ManaCost.cs"] = (20, "the cost itself: parsing, mana value, combining, reducing, display and the resolutions"),
        ["Majik.Core/Cards/CardColors.cs"] = (1, "a card's colours include its hybrid pips' colours (CR 202.2d)"),
        ["Majik.Core/Costs/PhyrexianManaAlternativeCost.cs"] = (1, "rebuilds the printed cost without its Phyrexian pips"),
        ["Majik.Core.Api/PriorityLegalActions.cs"] = (1, "counts pips for the Phyrexian life estimate (#3885)"),
    };

    private static readonly Regex Read = new(@"\.HybridPips\b|\bHybridPips\b");

    [Fact]
    public void OnlyTheCostItself_ReadsHybridPips()
    {
        var root = RepoRoot();
        var found = new Dictionary<string, int>();
        foreach (var project in new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.Server" })
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (rel.Contains("/obj/") || rel.Contains("/bin/") || rel.Contains("/Frozen/")) continue;
                var n = File.ReadLines(path)
                    .Select(l => l.TrimStart())
                    .Where(l => !l.StartsWith("//", StringComparison.Ordinal))
                    .Sum(l => Read.Matches(l).Count);
                if (n > 0) found[rel] = n;
            }
        }

        found.Should().BeEquivalentTo(Allowed.ToDictionary(kv => kv.Key, kv => kv.Value.Count),
            "hybrid pips are paid by one rule, ManaCost.HybridResolutions; list a new read here with its reason");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
