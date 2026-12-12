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
    /// (CR 608.2g). The effect says so explicitly (<c>EffectCast</c>); it is
    /// never inferred from how the cast is paid, and only cascade, suspend and
    /// the cast of a copy (CR 707.12) make one. The player's own proposed cast
    /// never can. Every cast, by whoever, is the driver's one call.</summary>
    [Fact]
    public void OnlyCascadeSuspendAndCopies_CastWithoutPriority()
    {
        Uses(@"\bEffectCast\.(WithoutPaying|PayingItsCosts|FromSuspend)\b").Should().Equal(
            "Majik.Core/Game/TurnDriver.cs", "Majik.Core/Keywords/CascadeAction.cs", "Majik.Core/Primitives/CardCopies.cs");

        var driver = File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Core", "Game", "TurnDriver.cs"));
        Regex.Matches(driver, @"\.CastAsync\(").Should().HaveCount(1);
        Regex.Matches(driver, @"\bEffectCast\.").Should().HaveCount(1, "suspend's");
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
        File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Core", "Game", "Offering", "CastOptions.cs"))
            .Should().NotMatchRegex(@"new \w*(AdditionalCost|BasicLandCost)\(");

    /// <summary>#5246: a permission that names no price casts the card as from
    /// the hand (CR 118.9a), so a cost the cast options offer for that cast
    /// must not test the zone itself: <c>CastFrom</c> is the one judge of it
    /// (CR 601.3). The costs that do read it (as <c>card.Zone</c> or as the
    /// hand holding the card) are pinned here, each because its rules text ties
    /// it to a zone (flashback, escape, madness, the exile and graveyard
    /// permissions, miracle, fuse, suspend, the graveyard blitz of Tenacious
    /// Underdog) or because no cast option offers it outside the hand yet
    /// (#5282). An adventure (CR 715.3), a split card's half (CR 709.3) and a
    /// blitz cast from the hand are not zone-bound: each is cast from any zone
    /// its card may be (#5284), and a fused cast is kept to the hand by
    /// <c>CastFrom</c> (CR 702.102a). A cost added to this list must be one
    /// of those; evoke, spectacle, pitch and a printed alternative never are.</summary>
    [Fact]
    public void AnAlternativeCost_AsksItsCastZone_OnlyWhereItsRulesTieItToOne() =>
        Uses(@"\bcard\??\.Zone\b|\.Hand\.(ContainsCard|GetCards\(\)\.Contains)\(card\)")
            .Where(f => f.StartsWith("Majik.Core/Costs/") && f is not
                ("Majik.Core/Costs/ObjectCostSelection.cs" or "Majik.Core/Costs/PaidObjectCost.cs"))
            .Should().Equal(
            "Majik.Core/Costs/BlitzAlternativeCost.cs",
            "Majik.Core/Costs/CastFromExileAlternativeCost.cs",
            "Majik.Core/Costs/ConvokeAlternativeCost.cs",
            "Majik.Core/Costs/DelveAlternativeCost.cs",
            "Majik.Core/Costs/EscapeAlternativeCost.cs",
            "Majik.Core/Costs/ExileCastAlternativeCost.cs",
            "Majik.Core/Costs/FlashAlternativeCost.cs",
            "Majik.Core/Costs/FlashbackAlternativeCost.cs",
            "Majik.Core/Costs/FuseAlternativeCost.cs",
            "Majik.Core/Costs/GraveyardCastAlternativeCost.cs",
            "Majik.Core/Costs/GraveyardNonOwnerCastAlternativeCost.cs",
            "Majik.Core/Costs/MadnessAlternativeCost.cs",
            "Majik.Core/Costs/MiracleAlternativeCost.cs",
            "Majik.Core/Costs/OverloadAlternativeCost.cs",
            "Majik.Core/Costs/PayManaIfThirteenCreaturesAlternativeCost.cs",
            "Majik.Core/Costs/SurgeAlternativeCost.cs",
            "Majik.Core/Costs/SuspendAlternativeCost.cs");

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
