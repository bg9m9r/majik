using Majik.Core.Zones;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Players;
using Xunit;
using Xunit.Abstractions;
using Majik.TestSupport;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4096 — CR 602.2b / 601.2b: the player chooses the card a cost discards,
/// before paying. The class: every cost that discards a card. Each one either
/// asks (<see cref="IChooseCardToDiscardCost"/>: the activation dispatch
/// prompts among the eligible cards) or is on the exact list below with the
/// reason it does not.
/// </summary>
[Trait("Category", "Guard")]
public sealed class DiscardCostChoiceGuardTests(ITestOutputHelper output)
{
    private readonly TestGame _game = new();
    /// <summary>Cost classes that discard without asking the player to pick
    /// one card, each with its reason. Exact, both ways.</summary>
    private static readonly IReadOnlyDictionary<string, string> NotAsked = new Dictionary<string, string>
    {
        ["DiscardSelfCost"] = "discards the card itself (cycling, channel): nothing to choose",
        ["DiscardXCardsAdditionalCost"] = "asks for its X cards itself (Nahiri's Wrath)",
        ["PrintedAlternativeCost"] = "a spell alternative cost: the cast asks for its cards itself, with Cancel (AlternativeCostChoice)",
        ["PitchAndDiscardAlternativeCost"] = "a spell alternative cost built with the card to discard already chosen (Foil)",
    };

    private static readonly Regex CostClass = new(
        @"class\s+(?<name>\w+Cost)\b[^{]*\{", RegexOptions.Compiled);

    /// <summary>Every class named *Cost in Majik.Core whose body discards a card.</summary>
    private static IReadOnlyList<string> DiscardingCostClasses()
    {
        var root = Path.Combine(RepoRoot(), "Majik.Core");
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(file);
            var matches = CostClass.Matches(text).Cast<Match>().ToList();
            for (var i = 0; i < matches.Count; i++)
            {
                var start = matches[i].Index;
                var end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
                var body = text[start..end];
                if (body.Contains("DiscardCard(", StringComparison.Ordinal) || body.Contains("DiscardChosen(", StringComparison.Ordinal))
                    found.Add(matches[i].Groups["name"].Value);
            }
        }
        return found.ToList();
    }

    [Fact]
    public void EveryCostThatDiscards_AsksThePlayer_OrIsListedWithItsReason()
    {
        var asking = typeof(IChooseCardToDiscardCost).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && (typeof(IChooseCardToDiscardCost).IsAssignableFrom(t)
                // a discard of several chosen cards asks through the same card choice
                || typeof(IChooseCardsCost).IsAssignableFrom(t)))
            .Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var discarding = DiscardingCostClasses();
        foreach (var name in discarding)
            output.WriteLine($"{name}: {(asking.Contains(name) ? "asks" : NotAsked.GetValueOrDefault(name, "NOT LISTED"))}");

        discarding.Where(n => !asking.Contains(n) && !NotAsked.ContainsKey(n)).Should().BeEmpty(
            "a cost that discards a card the player chooses implements IChooseCardToDiscardCost, so the activation asks (CR 602.2b)");
        NotAsked.Where(e => string.IsNullOrWhiteSpace(e.Value)).Select(e => e.Key).Should().BeEmpty("every list entry carries its reason");
        NotAsked.Keys.Where(n => !discarding.Contains(n)).Should().BeEmpty("the list names only classes that exist and discard");
        NotAsked.Keys.Where(asking.Contains).Should().BeEmpty("a class that asks is not on the list");
        asking.Where(discarding.Contains).Should().BeEquivalentTo(new[]
        {
            "DiscardACardCost", "DiscardFilteredCost", "DiscardCardsCost",
            // #4133 — the spell additional costs ask through the same card choice.
            "DiscardACardAdditionalCost", "DiscardACreatureCardAdditionalCost",
            "DiscardACardOrPayLifeAdditionalCost", "DiscardACardOrPayManaAdditionalCost",
            "EscalateDiscardAdditionalCost", "DiscardTypedCardAdditionalCost", "DiscardCardsAdditionalCost",
            "SacrificeAnArtifactOrDiscardCardAdditionalCost", "SacrificeCreatureOrDiscardCardAdditionalCost",
        });
    }

    /// <summary>
    /// Each asking cost never picks for the player: with two eligible cards
    /// and no choice it refuses to pay and the hand is unchanged; with a
    /// choice it discards exactly that card; with one eligible card it pays.
    /// </summary>
    [Theory]
    [InlineData(typeof(DiscardACardCost), "Grizzly Bears", "Forest")]
    [InlineData(typeof(DiscardFilteredCost), "Grizzly Bears", "Craw Wurm")]
    [InlineData(typeof(DiscardFilteredCost), "Forest", "Swamp")]
    // #4133 — the spell additional costs follow the same rule.
    [InlineData(typeof(DiscardACardAdditionalCost), "Grizzly Bears", "Forest")]
    [InlineData(typeof(DiscardACardOrPayLifeAdditionalCost), "Grizzly Bears", "Forest")]
    [InlineData(typeof(DiscardACardOrPayManaAdditionalCost), "Grizzly Bears", "Forest")]
    [InlineData(typeof(EscalateDiscardAdditionalCost), "Grizzly Bears", "Forest")]
    [InlineData(typeof(SacrificeAnArtifactOrDiscardCardAdditionalCost), "Grizzly Bears", "Forest")]
    [InlineData(typeof(SacrificeCreatureOrDiscardCardAdditionalCost), "Grizzly Bears", "Forest")]
    public void AnAskingCost_NeverTakesTheFirstCard(Type costType, string first, string second)
    {
        var alice = _game.Alice;
        ICard Make(string name) => name is "Forest" or "Swamp" ? new Land(name) : new Creature(name, "{1}{G}", 2, 2);
        var a = Make(first);
        var b = Make(second);
        var spell = new Card("Lightning Bolt", "{R}");
        _game.Place(alice, a, ZoneType.Hand);
        _game.Place(alice, spell, ZoneType.Hand);
        _game.Place(alice, b, ZoneType.Hand);
        var cost = (IChooseCardToDiscardCost)(costType == typeof(EscalateDiscardAdditionalCost)
            ? new EscalateDiscardAdditionalCost(spell)
            : costType == typeof(DiscardFilteredCost)
                ? (first == "Forest" ? DiscardFilteredCost.LandCard() : DiscardFilteredCost.CreatureCard())
                : Activator.CreateInstance(costType)!);
        if (costType == typeof(DiscardFilteredCost) || costType.Name.Contains("Creature", StringComparison.Ordinal) && !costType.Name.StartsWith("Sacrifice", StringComparison.Ordinal)
            || costType.Name.Contains("Land", StringComparison.Ordinal))
            cost.EligibleDiscards(alice).Should().BeEquivalentTo(new[] { a, b }, "only the eligible cards are offered");

        var unchosen = () => cost.Pay(alice);
        unchosen.Should().Throw<InvalidPlayerActionException>("the cost never chooses for the player");
        alice.Zones.Hand.Count.Should().Be(3);

        cost.Target = b;
        cost.Pay(alice);
        alice.Zones.Graveyard.GetCards().Should().ContainSingle().Which.Should().BeSameAs(b);
        alice.Zones.Hand.GetCards().Should().Contain(a);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found");
    }
}
