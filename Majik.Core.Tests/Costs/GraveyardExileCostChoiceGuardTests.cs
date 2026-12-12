using Majik.Core.Zones;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.Exceptions;
using Majik.Core.Players;
using Xunit;
using Xunit.Abstractions;
using Majik.TestSupport;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #4133 — CR 601.2h / 602.2b: the player chooses the graveyard cards a cost
/// exiles. The class: every cost class that moves cards from a graveyard to
/// exile. Each one either asks (<see cref="IChooseCardsCost"/>, through the
/// one card choice shared with discards) or is on the exact list below with
/// its reason.
/// </summary>
[Trait("Category", "Guard")]
public sealed class GraveyardExileCostChoiceGuardTests(ITestOutputHelper output)
{
    private readonly TestGame _game = new();
    private static readonly IReadOnlyDictionary<string, string> NotAsked = new Dictionary<string, string>
    {
        ["ExileSelfFromGraveyardCost"] = "exiles the card itself (unearth-style, scavenge): nothing to choose",
        ["DelveAlternativeCost"] = "a shim of the test-only cost probes, built by no game; removed with them (#4875)",
    };

    private static readonly Regex CostClass = new(@"class\s+(?<name>\w+Cost)\b[^{]*\{", RegexOptions.Compiled);

    private static readonly Regex FromGraveyard = new(
        @"Graveyard\.RemoveCard|MoveCard\([^)]*Graveyard", RegexOptions.Compiled);

    /// <summary>Every class named *Cost in Majik.Core whose body moves a
    /// graveyard card to exile.</summary>
    private static IReadOnlyList<string> GraveyardExilingCostClasses()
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
                var batch = body.Contains("MoveNonbattlefieldCards(", StringComparison.Ordinal)
                    && body.Contains("ZoneType.Exile", StringComparison.Ordinal)
                    && (body.Contains("Zones.Graveyard", StringComparison.Ordinal) || body.Contains("ZoneType.Graveyard", StringComparison.Ordinal));
                if (batch || FromGraveyard.IsMatch(body) && body.Contains("Exile", StringComparison.Ordinal))
                    found.Add(matches[i].Groups["name"].Value);
            }
        }
        return found.ToList();
    }

    [Fact]
    public void EveryCostThatExilesFromAGraveyard_AsksThePlayer_OrIsListedWithItsReason()
    {
        // Asked through the one card choice (IChooseCardsCost), or, for a
        // payment of part of the total (delve, #4860), by TotalCostPayments.
        var asking = typeof(IChooseCardsCost).Assembly.GetTypes()
            .Where(t => !t.IsAbstract
                && (typeof(IChooseCardsCost).IsAssignableFrom(t) || typeof(IPaysPartOfTotal).IsAssignableFrom(t)))
            .Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var exiling = GraveyardExilingCostClasses();
        foreach (var name in exiling)
            output.WriteLine($"{name}: {(asking.Contains(name) ? "asks" : NotAsked.GetValueOrDefault(name, "NOT LISTED"))}");

        exiling.Where(n => !asking.Contains(n) && !NotAsked.ContainsKey(n)).Should().BeEmpty(
            "a cost that exiles graveyard cards the player chooses implements IChooseCardsCost (or IPaysPartOfTotal), so the cast or activation asks (CR 601.2h, 602.2b)");
        NotAsked.Keys.Where(n => !exiling.Contains(n)).Should().BeEmpty("the list names only classes that exist and exile from a graveyard");
        NotAsked.Keys.Where(asking.Contains).Should().BeEmpty("a class that asks is not on the list");
        asking.Where(exiling.Contains).Should().BeEquivalentTo(new[]
        {
            "ExileCardsFromGraveyardAdditionalCost", "ExileCreaturesFromGraveyardAdditionalCost", "ExileLandCardFromGraveyardCost",
            "ExileGraveyardCardsAdditionalCost", "ExileGraveyardCardsCost",
            "DelveCost", "EscapeAlternativeCost",
        });
    }

    public static TheoryData<string> AskingCosts => new()
    {
        nameof(ExileCardsFromGraveyardAdditionalCost),
        nameof(ExileCreaturesFromGraveyardAdditionalCost),
        nameof(ExileLandCardFromGraveyardCost),
        nameof(ExileGraveyardCardsCost),
    };

    private static IChooseCardsCost Make(string name) => name switch
    {
        nameof(ExileCardsFromGraveyardAdditionalCost) => new ExileCardsFromGraveyardAdditionalCost(2),
        nameof(ExileCreaturesFromGraveyardAdditionalCost) => new ExileCreaturesFromGraveyardAdditionalCost(2),
        nameof(ExileGraveyardCardsCost) => new ExileGraveyardCardsCost(2, "two cards"),
        _ => new ExileLandCardFromGraveyardCost(),
    };

    private static void Pay(IChooseCardsCost cost, Player p)
    {
        if (cost is IAdditionalCost a) a.Pay(p);
        else ((ICost)cost).Pay(p);
    }

    /// <summary>
    /// Each asking cost never picks for the player: with more eligible cards
    /// than it needs and no choice it refuses and the graveyard is unchanged;
    /// with a choice it exiles exactly those cards.
    /// </summary>
    [Theory]
    [MemberData(nameof(AskingCosts))]
    public void AnAskingCost_NeverTakesTheFirstCards(string costName)
    {
        var alice = _game.Alice;
        var lands = costName == nameof(ExileLandCardFromGraveyardCost);
        ICard Make1(string n) => lands ? new Land(n) : new Creature(n, "{1}{G}", 2, 2);
        var cards = new[] { Make1("A1"), Make1("A2"), Make1("A3") };
        foreach (var c in cards) _game.Place(alice, c, ZoneType.Graveyard);
        var cost = Make(costName);

        var unchosen = () => Pay(cost, alice);
        unchosen.Should().Throw<InvalidPlayerActionException>("the cost never chooses for the player");
        alice.Zones.Graveyard.Count.Should().Be(3);

        var chosen = cards.Skip(3 - cost.CardCount).ToList();
        cost.ChooseCards(chosen);
        Pay(cost, alice);
        alice.Zones.Exile.GetCards().Should().BeEquivalentTo(chosen);
        alice.Zones.Graveyard.GetCards().Should().Contain(cards[0]);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found");
    }
}
