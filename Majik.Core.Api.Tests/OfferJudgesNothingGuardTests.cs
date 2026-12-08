using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4604 — the offer is the dry run of the stages (CR 601.2, 602.2): the code
/// that builds it lists what there is to try and asks
/// <c>OfferDryRun</c>. A rule judged here as well would be a second answer that
/// can differ from the one the action gets. Add the rule to its stage instead.
/// </summary>
public sealed class OfferJudgesNothingGuardTests
{
    private static readonly string[] OfferCode =
    [
        "Majik.Core.Api/PriorityLegalActions.cs",
        "Majik.Core.Api/CastOptions.cs",
        "Majik.Core.Api/OfferedPriorityActions.cs",
        "Majik.Bot/Search/LegalActionEnumerator.cs",
        "Majik.Bot/Strategies/DeckStrategyHelpers.cs",
    ];

    private static readonly Regex Judgement = new(
        @"\b(ActionValidator|ActivationLegality|TargetFeasibility|CastingPermission|CastingRestrictions"
        + @"|ActivatedAbilityRestrictions|ManaPaymentResolver|CanPayWithAnySource|IsPayable|CanActivateNow"
        + @"|CanPay\w*|CanCastFor|CanAfford\w*)\b");

    [Fact]
    public void TheCodeThatBuildsTheOffer_JudgesNoRuleOfItsOwn()
    {
        var root = RepoRoot();
        var found = OfferCode.SelectMany(file => File.ReadLines(Path.Combine(root, file))
            .Select((line, i) => (File: file, Line: i + 1, Code: line.Trim()))
            .Where(l => !l.Code.StartsWith("//") && Judgement.IsMatch(l.Code))
            .Select(l => $"{l.File}:{l.Line}: {l.Code}"));

        found.Should().BeEmpty("legality belongs to the stage that would do the action, whose dry run is the offer");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
