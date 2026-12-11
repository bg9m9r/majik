using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Costs;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Payments;

/// <summary>
/// CR 107.4h (#5451) — {S} counts toward a cost's mana value like generic
/// mana but only mana from a snow source pays it. <see cref="ManaCost"/> keeps
/// it inside <see cref="ManaCost.Generic"/>, tagged by <see cref="ManaCost.Snow"/>,
/// so code that rebuilds a cost or reads its generic part can lose the tag.
/// </summary>
[Trait("Category", "Guard")]
public sealed class SnowIsNotGenericGuardTests
{
    // Two {S} beside everything else a cost can hold.
    private static readonly ManaCost Cost = ManaCost.Parse("{X}{2}{C}{S}{S}{W}{W/U}{G/P}");

    private static Player Anyone()
    {
        using var game = new TestGame();
        return game.Alice;
    }

    private static readonly Dictionary<string, Func<ManaCost, ManaCost>> Changes = new()
    {
        ["WithMinimumTotal"] = c => c.WithMinimumTotal(20),
        ["AddGenericCost"] = c => c.AddGenericCost(3),
        ["WithX"] = c => c.WithX(2),
        ["WithXPaid"] = c => c.WithXPaid(2),
        ["Combine"] = c => ManaCost.Parse("{1}").Combine(c),
        ["WithPlainPips"] = c => c.WithPlainPips(0, 0, 0, 0, 0, 0),
        ["WithGeneric"] = c => c.WithGeneric(0),
        ["PayPhyrexian"] = c => c.PayPhyrexian([ManaColor.Green]),
        ["WithColoredFoldedToGeneric"] = c => c.WithColoredFoldedToGeneric(),
        ["WithSpendColors"] = c => c.ForPaymentBy(Anyone()),
        ["ForPaymentBy"] = c => c.ForPaymentBy(Anyone()),
    };

    [Fact]
    public void EveryChangeToACost_KeepsItsSnowSymbols()
    {
        var methods = typeof(ManaCost)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(m => m.ReturnType == typeof(ManaCost) && !m.IsSpecialName && !m.Name.Contains('<'))
            .Select(m => m.Name)
            .Distinct()
            .ToList();

        methods.Should().BeSubsetOf(Changes.Keys, "a new way to change a cost is listed here, to check it keeps {S}");
        foreach (var (name, change) in Changes)
        {
            var changed = change(Cost);
            changed.Snow.Should().Be(2, $"{name} keeps both {{S}}");
            changed.PlainGeneric.Should().BeGreaterThanOrEqualTo(0, $"{name} keeps {{S}} inside the generic amount");
            changed.HybridResolutions().Should().OnlyContain(r => r.Snow == 2, $"{name}'s resolutions keep {{S}}");
        }
    }

    [Fact]
    public void AReductionOfGenericMana_StopsAtTheSnowSymbols()
    {
        var reduced = ManaCost.Parse("{1}{S}{S}").WithGeneric(0);

        reduced.ToBraceString().Should().Be("{S}{S}");
    }

    [Fact]
    public void ThePhyrexianAlternativeCost_KeepsTheOtherSymbols()
    {
        var alternative = PhyrexianManaAlternativeCost.ForPrintedCost(ManaCost.Parse("{1}{C}{S}{B/P}"));

        alternative.AlternativeManaCost.ToBraceString().Should().Be("{1}{C}{S}");
    }

    [Fact]
    public void ManaFromNoSnowSource_NeverPaysTheSnowSymbol()
    {
        var plenty = new ManaCounts(5, 5, 5, 5, 5, 5);

        plenty.CanPay(ManaCost.Parse("{S}")).Should().BeFalse();
        plenty.Pay(ManaCost.Parse("{S}")).Success.Should().BeFalse();
        CostSymbol.TryParse("{S}", out var symbol).Should().BeTrue();
        foreach (var type in Enum.GetValues<ManaColor>())
            symbol.IsPaidBy(type).Should().BeFalse($"a type of mana, {type}, says nothing about its source");
    }

    // Generic minus colorless is the generic part and {S} together.
    private static readonly Regex GenericLessColorless = new(@"\bGeneric\s*-\s*(\w+\.)*Colorless\b");

    [Fact]
    public void OnlyTheCostItself_WorksOutThePlainGenericPart()
    {
        var root = RepoRoot();
        var found = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.Server", "Majik.Core.Api.Tests", "Majik.TestSupport" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Select(path => (Path: path, Rel: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(f => !f.Rel.Contains("/obj/") && !f.Rel.Contains("/bin/") && f.Rel != "Majik.Core/ValueObjects/ManaCost.cs")
            .Where(f => File.ReadLines(f.Path).Any(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)
                && GenericLessColorless.IsMatch(l)))
            .Select(f => f.Rel);

        found.Should().BeEmpty("read ManaCost.PlainGeneric: {S} is not generic mana (CR 107.4h)");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found");
    }
}
