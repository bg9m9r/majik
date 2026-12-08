using FluentAssertions;
using Majik.Bot.Tests.Invariants;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #4587 — the shadow of the layer engine in bot games (structural step 6.5): a
/// planted difference fails the gate and the invariant soak, and a game is the
/// same with the shadow as without it.
/// </summary>
[Collection(HandlerHookCollection.Name)]
public sealed class LayerShadowInTheGateTests
{
    private const int MaxTurns = 30;
    private static readonly TimeSpan GameTimeout = TimeSpan.FromSeconds(120);
    private readonly ITestOutputHelper _out;
    public LayerShadowInTheGateTests(ITestOutputHelper output) => _out = output;

    private static LayerShadow Planted() => new() { Plant = row => row with { Name = row.Name + " (planted)" } };

    [Fact]
    public async Task APlantedDifference_FailsTheGate()
    {
        GateGameResult result;
        using (FullGameGateRunner.CaptureHandlerFaults())
            result = await FullGameGateTests.PlayAsync(FullGameGateTests.AllGames().First(FullGameGateTests.IsShadowed), Planted);

        var problems = FullGameGateRunner.LayerShadowProblems([result]);

        problems.Should().Contain(p => p.StartsWith("LayerShadow|(no effect)|name:", StringComparison.Ordinal));
        GateAllowListPolicy.Judge(problems, [], GateAllowListPolicy.ModeFromEnvironment(), _ => true)
            .Failures.Should().NotBeEmpty("the gate gives its policy these as new failures");
    }

    [Fact]
    [ExpectsContainedFault] // chaos games: the soak accounts for faults itself
    public async Task APlantedDifference_FailsTheInvariantSoak()
    {
        var summary = Path.GetTempFileName();
        var before = Environment.GetEnvironmentVariable("MAJIK_INVARIANT_SOAK_SUMMARY");
        Environment.SetEnvironmentVariable("MAJIK_INVARIANT_SOAK_SUMMARY", summary);
        try
        {
            var soak = () => new InvariantSoakTests(_out).SoakAsync([InvariantSoakTests.Games(1)[0]], Planted);

            (await soak.Should().ThrowAsync<Xunit.Sdk.XunitException>())
                .Which.Message.Should().Contain("LayerShadow|(no effect)|name:");
        }
        finally
        {
            Environment.SetEnvironmentVariable("MAJIK_INVARIANT_SOAK_SUMMARY", before);
            File.Delete(summary);
        }
    }

    [Fact]
    public void TheGate_ShadowsTheSamePartOfItsGames_AndEveryChaosGame()
    {
        var shadowed = FullGameGateTests.AllGames().Where(FullGameGateTests.IsShadowed).ToList();

        var decks = Majik.Bot.Decks.BotDeckCatalog.AllArchetypes.Count;
        shadowed.Should().HaveCount(decks, "the shadow's time is the gate's: one bot game for each deck");
        shadowed.Select(g => g.Seed).Distinct().Should().HaveCount(2);
        shadowed.Select(g => g.DeckA).Distinct().Should().BeEquivalentTo(Majik.Bot.Decks.BotDeckCatalog.AllArchetypes);
        shadowed.Select(g => g.DeckB).Distinct().Should().BeEquivalentTo(Majik.Bot.Decks.BotDeckCatalog.AllArchetypes);
        FullGameGateTests.ChaosGames().Should().OnlyContain(g => FullGameGateTests.IsShadowed(g));
    }

    /// <summary>The shadow only observes: seeded games end the same with it and
    /// without it, after the same number of turns and events.</summary>
    [Fact]
    public async Task AGame_IsTheSameWithTheShadowAsWithout()
    {
        var games = FullGameGateTests.AllGames().Where((_, i) => i % 353 == 0).ToList();
        using var faults = FullGameGateRunner.CaptureHandlerFaults();
        foreach (var game in games)
        {
            var with = await FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout, shadow: static () => new LayerShadow());
            var without = await FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout);

            (with.Winner, with.Turns, with.Events).Should().Be((without.Winner, without.Turns, without.Events), game.ToString());
            with.Shadow!.Comparisons.Should().BeGreaterThan(0);
        }
    }
}
