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
[Trait("Category", "Guard")]
public sealed class OfferJudgesNothingGuardTests
{
    private static readonly string[] OfferCode =
    [
        "Majik.Core.Api/PriorityLegalActions.cs",
        "Majik.Core/Game/Offering/CastOptions.cs",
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
        var found = OfferCode.SelectMany(file => Code(Path.Combine(root, file))
            .Where(l => Judgement.IsMatch(l.Text))
            .Select(l => $"{file}:{l.Line}: {l.Text}"));

        found.Should().BeEmpty("legality belongs to the stage that would do the action, whose dry run is the offer");
    }

    /// <summary>#4102 — an effect that casts a card while it resolves asks
    /// whether that cast would be refused before offering it to the player.</summary>
    [Fact]
    public void EveryEffectThatCasts_AsksTheDryRunFirst()
    {
        var root = RepoRoot();
        var casts = new Regex(@"\.CastWhileResolving\b|\bCastWhileResolving: \{");
        var asks = new Regex(@"\bWhyNotCastWhileResolving\b");
        var unasked = Directory.EnumerateFiles(Path.Combine(root, "Majik.Core"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(path => Code(path).Any(l => casts.IsMatch(l.Text)) && !Code(path).Any(l => asks.IsMatch(l.Text)))
            .Select(path => Path.GetRelativePath(root, path));

        unasked.Should().BeEmpty("a player is never asked about a cast the game would reverse (CR 601.2, 732.1)");
    }

    private static IEnumerable<(int Line, string Text)> Code(string path) =>
        File.ReadLines(path)
            .Select((text, i) => (Line: i + 1, Text: text.Trim()))
            .Where(l => !l.Text.StartsWith("//"));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
