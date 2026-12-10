using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4509 — a game owns the stores behind the static registries, and
/// <see cref="Game.EnterScope"/> installs them.
/// </summary>
[Trait("Category", "Guard")]
public class GameScopeTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static GameFacade Empty() =>
        GameFacade.Create("Alice", "Bob", Array.Empty<ICard>(), Array.Empty<ICard>(), cardRepo: Repo);

    private static List<object> CurrentStores() =>
        RegistryStores.All.Select(r => RegistryStores.Current(r.Ambient)).ToList();

    private static List<object> StoresOf(Game.Game game) => typeof(GameRegistries)
        .GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
        .Select(p => p.GetValue(game.Services.Registries)!)
        .ToList();

    [Fact]
    public void EnterScope_InstallsTheGamesStore_OfEveryRegistry()
    {
        var facade = Empty();
        var game = facade.Game;

        RegistryStores.All.Should().HaveCount(18, "a new registry needs a store on GameRegistries");
        StoresOf(game).Should().HaveCount(18);
        using (game.EnterScope())
        {
            CurrentStores().Distinct(ReferenceEqualityComparer.Instance).Should().HaveCount(18);
            foreach (var (name, ambient) in RegistryStores.All)
                StoresOf(game).Should().Contain(s => ReferenceEquals(s, RegistryStores.Current(ambient)),
                    $"{name} resolves the game's own store");
        }
        foreach (var (name, ambient) in RegistryStores.All)
            StoresOf(game).Should().NotContain(s => ReferenceEquals(s, RegistryStores.Current(ambient)),
                $"{name} leaves the game's store when the scope ends");
    }

    [Fact]
    public void TheStores_LiveAsLongAsTheGame_AndBelongToItAlone()
    {
        var first = Empty();
        var second = Empty();
        var token = new object();

        using (first.Game.EnterScope())
            Majik.Core.Rules.SkipDrawRegistry.AddSkip(token, p => ReferenceEquals(p, first.Alice));

        using (first.Game.EnterScope())
            Majik.Core.Rules.SkipDrawRegistry.ShouldSkipDraw(first.Alice).Should().BeTrue("the entry outlives the scope");
        using (second.Game.EnterScope())
            Majik.Core.Rules.SkipDrawRegistry.ShouldSkipDraw(first.Alice).Should().BeFalse("another game has its own store");
        Majik.Core.Rules.SkipDrawRegistry.ShouldSkipDraw(first.Alice).Should().BeFalse("nothing went to the fallback");
    }

    [Fact]
    public void ACopysScope_OnTheLiveGamesFlow_RestoresTheLiveGames()
    {
        var facade = Empty();
        var copy = SandboxGame.From(new[] { facade.Alice, facade.Bob }, new GameRandom(1), _ => new ScriptedAgent()).Game;

        using (facade.Game.EnterScope())
        {
            var live = CurrentStores();
            using (copy.EnterScope())
                CurrentStores().Should().NotIntersectWith(live, "the copy has its own stores");
            CurrentStores().Should().Equal(live);
        }
    }

    [Fact]
    public async Task EnterScope_InstallsTheClockAndIdSource_TheGameWasStartedWith()
    {
        var facade = Empty();
        facade.ReplaceAliceAgent(new Majik.Bot.BotPlayerAgent(facade.Alice, new Majik.Bot.BotConfig("Burn", RandomSeed: 1)));
        facade.ReplaceBobAgent(new Majik.Bot.BotPlayerAgent(facade.Bob, new Majik.Bot.BotConfig("Burn", RandomSeed: 2)));
        var clock = new LogicalClock();
        var ids = new DeterministicIdSource(7);
        var ambientClock = LogicalClockScope.Current;

        using (facade.Game.EnterScope())
        {
            LogicalClockScope.Current.Should().BeSameAs(facade.Game.Clock, "the game owns its clock from build (#4510)");
            DeterministicIdScope.Current.Should().BeNull("not started: the caller's apply");
        }

        await facade.StartFullGameAsync(maxTurns: 1, rng: new GameRandom(7), logicalClock: clock, idSource: ids);
        await facade.FullGameTask!;

        using (facade.Game.EnterScope())
        {
            LogicalClockScope.Current.Should().BeSameAs(clock);
            DeterministicIdScope.Current.Should().BeSameAs(ids);
        }
        LogicalClockScope.Current.Should().BeSameAs(ambientClock);
        DeterministicIdScope.Current.Should().BeNull();

        // A snapshot or a concession, off the run's flow, takes the registries only.
        using (facade.Game.EnterRegistryScope())
        {
            LogicalClockScope.Current.Should().BeSameAs(ambientClock);
            DeterministicIdScope.Current.Should().BeNull();
        }
    }

    /// <summary>
    /// What a card registers while it is built is live for the whole game, with
    /// the card still in a library or sideboard. So an entry made there must
    /// ask where the card is when it is read. Both listed here do ("Skip your
    /// draw step" while on the battlefield); register on entry instead of
    /// adding to the list.
    /// </summary>
    [Fact]
    public void BuildingACard_RegistersNothing()
    {
        var facade = Empty();
        var wrote = new List<string>();

        foreach (var name in ImplementedCardNames.All.OrderBy(n => n, StringComparer.Ordinal))
        {
            if (Repo.GetByName(name) is not { } entity) continue;
            var before = InGame(facade.Game);
            facade.PopulateSideboard(facade.Alice, new[] { DeckCardShellBuilder.Build(entity) });
            var after = InGame(facade.Game);
            wrote.AddRange(after.Where(r => !r.Value.SequenceEqual(before[r.Key])).Select(r => $"{name}: {r.Key}"));
        }

        // Necropotence is refused as not playable (#4798); its entry asks where the card is, as the others do.
        wrote.Should().BeEquivalentTo(
            "Necrodominance: SkipDrawRegistry", "Necropotence: SkipDrawRegistry", "Solitary Confinement: SkipDrawRegistry");

        static Dictionary<string, IReadOnlyList<(string Field, object? Value)>> InGame(Game.Game game)
        {
            using var scope = game.EnterScope();
            return RegistryStores.Snapshot(RegistryStores.Current);
        }
    }
}

/// <summary>Reads the process-wide fallback stores, which tests running
/// alongside write to.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class RegistryFallbackCollection
{
    public const string Name = "registry fallback stores";
}

/// <summary>#4509 — nothing a real game registers reaches the process-wide
/// fallback stores.</summary>
[Collection(RegistryFallbackCollection.Name)]
public class FallbackStoresUntouchedByAGameTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    [Theory]
    [InlineData("MonoBlackMidrange", "EldraziRamp")]
    [InlineData("Burn", "Yawg")]
    public async Task AfterAFullFacadeGame_TheFallbackStoresAreUntouched(string deckA, string deckB)
    {
        List<ICard> Cards(IEnumerable<string> names) =>
            names.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList();
        var before = RegistryStores.Snapshot(RegistryStores.Fallback);

        var facade = GameFacade.Create("Alice", "Bob",
            Cards(Majik.Bot.Decks.BotDeckCatalog.Get(deckA)), Cards(Majik.Bot.Decks.BotDeckCatalog.Get(deckB)), cardRepo: Repo);
        // Cards that register while they are built, from the sideboard route too.
        facade.PopulateSideboard(facade.Alice, Cards(["Necrodominance", "Solitary Confinement"]));
        facade.ReplaceAliceAgent(new Majik.Bot.BotPlayerAgent(facade.Alice, new Majik.Bot.BotConfig(deckA, RandomSeed: 1)));
        facade.ReplaceBobAgent(new Majik.Bot.BotPlayerAgent(facade.Bob, new Majik.Bot.BotConfig(deckB, RandomSeed: 2)));
        await facade.StartFullGameAsync(maxTurns: 30, rng: new GameRandom(3));
        var result = await facade.FullGameTask!;
        facade.GetState();
        facade.Dispose();

        result.TurnsPlayed.Should().BeGreaterThan(1, "a game was played");
        var after = RegistryStores.Snapshot(RegistryStores.Fallback);
        foreach (var (registry, contents) in after)
            contents.Should().Equal(before[registry], $"{registry}'s fallback store");
    }
}
