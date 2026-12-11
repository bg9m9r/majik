using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// #4428 — every card that changes how many counters are put does it with one
/// shape (<see cref="CounterAmountReplacement{TIntent}"/>), and the affected
/// player orders them (CR 616.1).
/// </summary>
[Trait("Category", "Guard")]
public sealed class CounterAmountReplacementClassTests
{
    private readonly TestGame _game = new();

    /// <summary>Implemented cards whose text changes a number of counters, and
    /// the factory that registers each one's replacement.</summary>
    private static readonly Dictionary<string, string> Inventory = new(StringComparer.Ordinal)
    {
        ["Branching Evolution"] = "BranchingEvolutionFactory.cs",
        ["Conclave Mentor"] = "ConclaveMentorFactory.cs",
        ["Doubling Season"] = "DoublingSeasonFactory.cs",
        ["Hardened Scales"] = "HardenedScalesFactory.cs",
        ["Innkeeper's Talent"] = "InnkeepersTalentFactory.cs", // level 3, only what its controller puts: UncalledOverloadAbilityGrantCardsInAGameTests
        ["Solemnity"] = "SolemnityFactory.cs",
        ["Suncleanser"] = "SuncleanserFactory.cs",             // not wired in a game: #3977
        ["Vizier of Remedies"] = "VizierOfRemediesFactory.cs",
        ["Vorinclex, Monstrous Raider"] = "VorinclexMonstrousRaiderFactory.cs",
        ["Winding Constrictor"] = "WindingConstrictorFactory.cs",
    };

    private static readonly Regex ChangesACounterAmount = new(
        @"counters? would be (put|placed)|would (put|get) (one or more|a) [^.]*counters?" +
        @"|can't (have|get) [^.]*counters|counters can't be put|would get one or more \{E\}",
        RegexOptions.IgnoreCase);

    [Fact]
    public void EveryImplementedCardThatChangesACounterAmount_IsInTheInventory()
    {
        var found = new EmbeddedCardRepository()
            .Search(null, implementedOnly: true, limit: int.MaxValue)
            .Where(c => ChangesACounterAmount.IsMatch(c.OracleText ?? ""))
            .Select(c => c.Name);

        found.Should().BeEquivalentTo(Inventory.Keys,
            "a new one registers a CounterAmountReplacement and is added here with a real-game test");
    }

    [Fact]
    public void EveryInventoryFactory_UsesTheSharedShape()
    {
        var factories = Path.Combine(RepoRoot(), "Majik.Core", "CardData", "Factories");
        foreach (var file in Inventory.Values)
        {
            File.ReadAllText(Path.Combine(factories, file))
                .Should().MatchRegex(@"CounterAmountReplacement<|CounterPlacementByPlayer\.Register\(", "{0} changes a counter amount", file);
        }
    }

    [Fact]
    public void NoCounterReplacement_IsWrittenAnyOtherWay()
    {
        var types = typeof(CounterAmountChange).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsGenericTypeDefinition: false })
            .Where(t => typeof(IReplacementEffect<CounterAddIntent>).IsAssignableFrom(t)
                        || typeof(IReplacementEffect<PlayerCounterAddIntent>).IsAssignableFrom(t))
            .ToList();
        types.Should().NotBeEmpty();
        types.Should().OnlyContain(t => DerivesFromTheSharedShape(t));

        var lambda = new Regex(@"(LambdaReplacement|IReplacementEffect)<(Player)?CounterAddIntent>\s*\(");
        Directory.EnumerateFiles(Path.Combine(RepoRoot(), "Majik.Core"), "*.cs", SearchOption.AllDirectories)
            .Where(path => lambda.IsMatch(File.ReadAllText(path)))
            .Should().BeEmpty("a lambda could rewrite the event in ways the others cannot compose with");
    }

    // ---- ordering (no game: the bus's chooser stands in for the player) ----

    [Theory]
    [InlineData(null, 4)] // no game: the best order, (1 + 1) * 2
    [InlineData(0, 4)]
    [InlineData(1, 3)]    // 1 * 2 + 1
    public void PlayerCounters_TheAffectedPlayerOrdersTheReplacements(int? answer, int expected)
    {
        var alice = _game.Alice;
        var bus = _game.Services.Replacements;
        var asked = new List<(Player Player, IReadOnlyList<string> Orders)>();
        bus.OrderChooser = null; // the null case has no chooser at all
        if (answer is { } pick) bus.OrderChooser = (p, orders) => { asked.Add((p, orders)); return pick; };
        var source = OnBattlefield(alice);
        bus.Register<PlayerCounterAddIntent>(new ConditionalCounterAmountReplacement<PlayerCounterAddIntent>(
            source, CounterAmountChange.Twice, _ => true));
        bus.Register<PlayerCounterAddIntent>(new ConditionalCounterAmountReplacement<PlayerCounterAddIntent>(
            source, CounterAmountChange.PlusOne, _ => true));

        var placed = PlayerCountersService.Add(alice, CounterType.Energy, 1, bus);

        placed.Should().Be(expected);
        if (answer is null) return;
        var (player, orders) = asked.Should().ContainSingle().Subject;
        player.Should().BeSameAs(alice);
        orders.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(1, 0)]
    [InlineData(0, 0)]
    public void MinusOne_NeverGoesBelowZero(int amount, int expected) =>
        CounterAmountChange.MinusOne.Apply(amount).Should().Be(expected);

    [Fact]
    public void ManyReplacements_StillListEveryDistinctResult()
    {
        var alice = _game.Alice;
        var bus = _game.Services.Replacements;
        var source = OnBattlefield(alice);
        foreach (var change in Enumerable.Repeat(CounterAmountChange.PlusOne, 4)
                     .Concat(Enumerable.Repeat(CounterAmountChange.Twice, 3)))
        {
            bus.Register<PlayerCounterAddIntent>(new ConditionalCounterAmountReplacement<PlayerCounterAddIntent>(
                source, change, _ => true));
        }

        var results = bus.Orders(new PlayerCounterAddIntent(alice, CounterType.Energy, 1))
            .Select(o => o.Result!.Amount).Distinct().ToList();

        results.Max().Should().Be(40, "(1 + 4) * 8: every plus one before every doubling");
        results.Min().Should().Be(12, "1 * 8 + 4: every doubling first");
    }

    private ICard OnBattlefield(Player owner) =>
        _game.Place(owner, new Majik.Core.Cards.Enchantment("Source", "{0}"));

    private static bool DerivesFromTheSharedShape(Type type)
    {
        for (var t = type.BaseType; t != null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(CounterAmountReplacement<>)) return true;
        }
        return false;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
