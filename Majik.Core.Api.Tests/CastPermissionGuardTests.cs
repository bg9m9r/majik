using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5142 — where a spell may be cast from is judged in one place
/// (<c>CastFrom</c>, at CR 601.2a). Another way into the cast steps, or another
/// cast that skips the judge, would be a second path with its own rules.
/// </summary>
[Trait("Category", "Guard")]
public sealed class CastPermissionGuardTests
{
    [Fact]
    public void OnlyThe601_2aStage_AsksWhereACardMayBeCastFrom() =>
        Uses(@"\bCastFrom\.WhyNot\(").Should().Equal("Majik.Core/Game/Casting/ProposeTheSpell.cs");

    [Fact]
    public void OnlyTheCastFlow_RunsTheCastSteps() =>
        Uses(@"\bCastPipeline\.RunAsync\(").Should().Equal("Majik.Core/Game/SpellCastFlow.cs");

    [Fact]
    public void OnlyTheDriver_CastsASpell() =>
        Uses(@"\.CastAsync\(").Should().Equal("Majik.Core/Game/TurnDriver.cs");

    /// <summary>A cast made while an effect resolves is not a cast made with
    /// priority, so <c>CastFrom</c> leaves it to the effect that makes it
    /// (CR 608.2g). The dispatcher says so explicitly (<c>whileResolving:</c>);
    /// it is never inferred from how the cast is paid, and only cascade,
    /// suspend and the cast of a copy (CR 707.12) say it. The player's own
    /// proposed cast never can.</summary>
    [Fact]
    public void OnlyCascadeSuspendAndCopies_CastWithoutPriority()
    {
        Uses(@"\bwhileResolving:\s*true").Should().Equal("Majik.Core/Game/TurnDriver.cs");

        var driver = File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Core", "Game", "TurnDriver.cs"));
        Regex.Matches(driver, @"\.CastAsync\(").Should().HaveCount(4);
        Regex.Matches(driver, @"\bwhileResolving:\s*true").Should().HaveCount(3);
        Regex.Matches(driver, @"CastPayment\.Asked\(").Should().HaveCount(2);
    }

    /// <summary>#5147 — which costs a cast may be announced with is judged in
    /// one place (<c>CastCosts</c>, at CR 601.2b), and the costs a proposal
    /// carries reach the cast only through it.</summary>
    [Fact]
    public void OnlyThe601_2bStage_TakesTheProposedCostsIntoACast()
    {
        Uses(@"\bCastCosts\.WhyNot\(").Should().Equal("Majik.Core/Game/Casting/AnnounceChoices.cs");
        // The pipeline only sets aside an earlier cast's "A or B" answers.
        Uses(@"\bproposal\.Offered\b").Should().Equal(
            "Majik.Core/Game/Casting/CastCosts.cs", "Majik.Core/Game/Casting/CastPipeline.cs");
    }

    /// <summary>CR 702.34a — a cost a way of casting requires is added by the
    /// stage, so a cast proposed without the offer pays it too.</summary>
    [Fact]
    public void TheOffer_BuildsNoRequiredCost() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Core.Api", "CastOptions.cs"))
            .Should().NotMatchRegex(@"new \w*(AdditionalCost|BasicLandCost)\(");

    private static IEnumerable<string> Uses(string pattern)
    {
        var root = RepoRoot();
        var uses = new Regex(pattern);
        return new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.Server" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(path => File.ReadLines(path).Any(line => !line.TrimStart().StartsWith("//") && uses.IsMatch(line)))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
