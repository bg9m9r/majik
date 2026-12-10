using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4476 — CR 613.4: layer 7a has one mechanism, and a card's own power and
/// toughness abilities travel together when it is copied.
/// </summary>
[Trait("Category", "Guard")]
public sealed class PowerToughnessSublayerGuardTests
{
    /// <summary>Only a characteristic-defining ability (CR 604.3) applies in
    /// layer 7a, and it is a <see cref="Majik.Core.Cards.CharacteristicPowerToughness"/>
    /// the layer service applies itself. A registered effect belongs in 7b
    /// (sets), 7c (modifies) or 7d (switches).</summary>
    [Fact]
    public void NoContinuousEffectDeclaresLayer7a()
    {
        var uses = CoreSources()
            .Where(f => Path.GetFileName(f.Path) is not "ContinuousEffectsService.cs")
            .Where(f => f.Code.Contains("Layer.PT_Cda"))
            .Select(f => Path.GetFileName(f.Path));

        uses.Should().BeEmpty();
    }

    /// <summary>CR 707.2 — a token copy passes both of the source's abilities. There is one function that makes
    /// a token that's a copy (<c>TokenFactory.CreateCopies</c>, #3703); a second place that builds the
    /// characteristics of a copy by hand fails here.</summary>
    [Fact]
    public void EveryTokenCopyThatPassesTheDefiningAbility_PassesTheModifyingOneToo()
    {
        var copies = new Regex(@"DefinedPowerToughness:\s*(\w+)\.(?:CharacteristicPowerToughness|DefinedPowerToughness)");
        var missing = new List<string>();
        var sites = new List<string>();
        var seen = 0;
        foreach (var (path, code) in CoreSources())
            foreach (Match m in copies.Matches(code))
            {
                seen++;
                sites.Add(Path.GetFileName(path));
                if (!code.Contains($"OwnModifier: {m.Groups[1].Value}.PowerToughnessModifier"))
                    missing.Add(Path.GetFileName(path));
            }

        seen.Should().BeGreaterThan(0, "the scan found the copy site");
        sites.Distinct().Should().BeEquivalentTo(["TokenFactory.cs"], "one function makes a token that's a copy");
        missing.Should().BeEmpty();
    }

    private static IEnumerable<(string Path, string Code)> CoreSources()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        var root = Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found"), "Majik.Core");
        var skip = new[] { $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}" };
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !skip.Any(f.Contains))
            // Comments may name the layer; code is what is guarded.
            .Select(f => (f, string.Join('\n', File.ReadLines(f).Where(l => !l.TrimStart().StartsWith("//")))));
    }
}
