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
[Trait("Category", "Guard")]
public sealed class OnePipRuleGuardTests
{
    private static readonly Dictionary<string, (int Count, string Reason)> Allowed = new()
    {
        ["Majik.Core/ValueObjects/ManaCost.cs"] = (25, "the cost itself: parsing, mana value, combining, reducing, paying X (each {X} symbol), display, the resolutions, what produced mana leaves of a resolved cost (#3949), paying its Phyrexian pips and keeping a minimum for them (#3885)"),
        ["Majik.Core/Game/Devotion.cs"] = (1, "a hybrid symbol counts toward devotion (CR 700.5): counted, not paid"),
        ["Majik.Core/Cards/CardColors.cs"] = (1, "a card's colours include its hybrid pips' colours (CR 202.2d)"),
        ["Majik.Core/Costs/PhyrexianManaAlternativeCost.cs"] = (1, "rebuilds the printed cost without its Phyrexian pips"),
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

    /// <summary>
    /// CR 202.3f counts a {2/W} pip as 2 toward mana value, but CR 107.4e lets
    /// one {W} pay it, so <see cref="Majik.Core.ValueObjects.ManaCost.TotalValue"/>
    /// over-counts what a payment needs (Spectral Procession is 6 and three
    /// Plains pay it). An affordability bound reads
    /// <see cref="Majik.Core.ValueObjects.ManaCost.CheapestTotal"/>. Every
    /// TotalValue read in the payment, offer and bot code is listed with why it
    /// is not a bound.
    /// </summary>
    private static readonly Dictionary<string, (int Count, string Reason)> TotalValueReads = new()
    {
        ["Majik.Core/ValueObjects/ManaCost.cs"] = (2, "CheapestTotal itself: the least TotalValue over the resolutions; PayPhyrexian raising the mana left to a minimum (Trinisphere, CR 601.2f, #3885)"),
        ["Majik.Core/Payments/ManaAvailability.cs"] = (1, "a source's most output (MaxTotal), not a cost"),
        ["Majik.Core/Payments/Payment.cs"] = (1, "units counted against one hybrid resolution of the cost, not a bound"),
        ["Majik.Core/Costs/CostReductionAbility.cs"] = (2, "the Trinisphere minimum on the unresolved cost: a known gap with hybrid, Majik-Gaming-LLC/majik#3951"),
        ["Majik.Core/Costs/ReturnAPermanentAdditionalCost.cs"] = (1, "mana value to order which permanent a bot returns, not a payment bound"),
        ["Majik.Core/Costs/ExileGreenMVXAlternativeCost.cs"] = (1, "a card's mana value (CR 202.3)"),
        ["Majik.Core/Costs/ManaPaymentCostedSources.cs"] = (2, "maximum number of sources a hybrid resolution could spend, including its expensive half; maximum free output forgone by activating a filter"),
        ["Majik.Core/Costs/ManaPaymentResolver.cs"] = (2, "a mana ability's output, not a cost"),
        ["Majik.Core/Costs/ManaPaymentOptions.cs"] = (3, "a mana ability's output, not a cost: zero means known only when activated (#3916)"),
        ["Majik.Core/Costs/PayLifeEqualToManaValueAlternativeCost.cs"] = (1, "a card's mana value (CR 202.3)"),
        ["Majik.Core/Game/Casting/BecomeCast.cs"] = (1, "mana spent on the resolved total cost (CR 118.10)"),
        ["Majik.Core/Game/TurnDriver.cs"] = (1, "'is there any mana to pay' (> 0) for suspend"),
        ["Majik.Core/Game/Activating/ActivationStages.cs"] = (1, "'is there any mana to pay' (== 0) to word an activation's refusal"),
        ["Majik.Core/Players/Agents/PaymentOffer.cs"] = (1, "'is there any mana to pay' (> 0) in the question"),
        ["Majik.Core/Players/Agents/PaymentOfferPolicy.cs"] = (1, "a card's mana value (what is at stake); the cost reads CheapestTotal"),
        ["Majik.Core/Players/Agents/HeuristicBotAgent.cs"] = (19, "mana value for ordering, bids and evaluation; its bounds read CheapestTotal"),
        ["Majik.Core/Players/Agents/SacrificeTradePolicy.cs"] = (2, "mana value to order what a bot gives up and to weigh a trade, not a payment bound"),
        ["Majik.Core/Rules/ProtectionQuality.cs"] = (1, "a source's mana value for 'protection from mana value N or greater' (CR 202.3)"),
        ["Majik.Core/Rules/SpellManaValue.cs"] = (1, "a spell's mana value on the stack, X counted as announced (CR 202.3e, #4118)"),
        ["Majik.Core.Api/StateSnapshotter.cs"] = (1, "a card's mana value shown to the client (CR 202.3, #4118)"),
        ["Majik.Core/Combat/AttackRestriction.cs"] = (1, "an attack tax, generic mana only"),
        ["Majik.Core/Effects/DampingSphereCappedManaAbility.cs"] = (1, "a mana ability's output, not a cost"),
        ["Majik.Bot/BotPlayerAgent.cs"] = (2, "a card's mana value, and the generous upper size of the source search"),
        ["Majik.Bot/Evaluation/BoardEval.cs"] = (1, "mana value for evaluation"),
        ["Majik.Bot/Heuristic/LibraryPickPolicy.cs"] = (1, "mana value for evaluation"),
        ["Majik.Bot/Heuristic/MdfcFacePolicy.cs"] = (1, "mana value for evaluation"),
        ["Majik.Bot/Heuristic/MulliganPolicy.cs"] = (1, "mana value for evaluation"),
        ["Majik.Bot/Heuristic/PriorityPolicy.cs"] = (3, "mana value and tempo scores"),
        ["Majik.Bot/Heuristic/TargetPolicy.cs"] = (1, "mana value for evaluation"),
        ["Majik.Bot/Search/DeterminizedSearch.cs"] = (7, "the search's own score sum, not a cost"),
        ["Majik.Bot/Search/Mcts.cs"] = (1, "the search's own score sum, not a cost"),
        ["Majik.Bot/Search/LegalActionEnumerator.cs"] = (2, "a card's mana value, and a mana ability's output"),
        ["Majik.Bot/Search/ManaValueLockX.cs"] = (1, "a card's mana value, matched against Chalice's X (#4009)"),
    };

    private static readonly string[] PaymentCode =
    {
        "Majik.Core.Api", "Majik.Core/Costs", "Majik.Core/Game", "Majik.Core/Players", "Majik.Core/Rules",
        "Majik.Core/Combat", "Majik.Core/Effects", "Majik.Core/ValueObjects", "Majik.Core/Services",
        "Majik.Core/Stack", "Majik.Core/Payments", "Majik.Bot", "Majik.Server",
    };

    private static readonly Regex TotalValueRead = new(@"\.TotalValue\b");

    [Fact]
    public void NoAffordabilityBound_ReadsTheManaValue()
    {
        var root = RepoRoot();
        var found = new Dictionary<string, int>();
        foreach (var dir in PaymentCode)
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (rel.Contains("/obj/") || rel.Contains("/bin/") || rel.Contains("/Frozen/")) continue;
                var n = File.ReadLines(path)
                    .Select(l => l.TrimStart())
                    .Where(l => !l.StartsWith("//", StringComparison.Ordinal))
                    .Sum(l => TotalValueRead.Matches(l).Count);
                if (n > 0) found[rel] = n;
            }
        }

        found.Should().BeEquivalentTo(TotalValueReads.ToDictionary(kv => kv.Key, kv => kv.Value.Count),
            "a bound on what can be paid reads ManaCost.CheapestTotal ({2/W} as one); list another TotalValue read here with its reason");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
