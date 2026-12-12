using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Costs;

[Trait("Category", "Guard")]
public sealed partial class FilteredObjectCostGuardTests
{
    [Fact]
    public void OnlyThePaymentPlannerPromptsForAFilteredCost()
    {
        var tree = Ratchet.Working;
        var callers = tree.MatchingFiles("Majik.Core",
                @"\.\s*(?:ChooseFilteredObjectsAsync|AskForFilteredObjectsAsync)\s*\(|\bPayChosenAsync\s*\(")
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal));
        callers.Should().BeEquivalentTo(new[] { "Majik.Core/Payments/ObjectPayment.cs", "Majik.Core/Payments/Payment.cs" },
            "a cost prompt must test a completion of the whole payment");
    }

    [Fact]
    public void HandWrittenObjectPickersOnlyShrink()
    {
        Ratchet.Rises("hand-written-object-cost-pickers", tree => tree.MatchingFiles("Majik.Core",
                "ISacrificeChoiceCost|IChoosePermanentToSacrificeCost|IChooseCardToDiscardCost|SacrificeFilteredCost|SacrificeOneAdditionalCost")
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal))
            .SelectMany(path => Picker().Matches(tree.Read(path) ?? string.Empty))
            .Select(match => match.Groups["name"].Value)
            .Where(name => name is not ("DiscardFilteredCost" or "SacrificeFilteredCost"))
            .GroupBy(name => name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal))
            .Should().BeEmpty("object costs use the shared selection (CR 118.3, 601.2h)");
    }

    [GeneratedRegex(@"^\s*(?:public|internal|private)\s+(?:(?:abstract|sealed|partial)\s+)*class\s+(?<name>\w+)\s*:\s*[^{};]*(?:\bISacrificeChoiceCost\b|\bIChoosePermanentToSacrificeCost\b|\bIChooseCardToDiscardCost\b|\bSacrificeFilteredCost\b|\bSacrificeOneAdditionalCost\b)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Picker();
}
