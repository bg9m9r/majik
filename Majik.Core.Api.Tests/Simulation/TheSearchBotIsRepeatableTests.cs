using System.Text;
using FluentAssertions;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Random;
using Xunit;

namespace Majik.Core.Api.Tests.Simulation;

/// <summary>
/// #4148 — a copy of the game now owns its behaviour and its services; the
/// search bot's results for a fixed seed are still the same run to run. Two
/// real games (Burn, four turns), the same seed, Bob the client's bot seat with the search
/// policy (work-bounded: an iteration cap, one search thread): the same
/// spells, activations and life totals in the same order.
/// </summary>
public sealed class TheSearchBotIsRepeatableTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <remarks>One deck and a short game: two search-bot games cost CI about
    /// as much as a minute on a hosted runner (#4209); this is the cost of checking
    /// determinism, not coverage.</remarks>
    [Fact]
    public async Task TheSameSeed_PlaysTheSameGame()
    {
        const string deck = "Burn";
        const int seed = 1;
        var first = await Play(deck, seed);
        var second = await Play(deck, seed);
        first.Should().NotBeEmpty();
        second.Should().Be(first);
    }

    private static async Task<string> Play(string deck, int seed)
    {
        using var ids = Majik.Core.Game.DeterministicIdScope.Push(new Majik.Core.Game.DeterministicIdSource(seed));
        var f = GameFacade.Create("Alice", "Bob", Cards(deck), Cards(deck), cardRepo: Repo);
        var log = new StringBuilder();
        f.EventBus.Subscribe<SpellCastEvent>(e => { lock (log) log.AppendLine($"cast {e.Spell.Card.Name}"); });
        f.EventBus.Subscribe<AbilityActivatedEvent>(e => { lock (log) log.AppendLine($"activate {e.GetType().Name}"); });
        f.EventBus.Subscribe<CardMovedEvent>(e => { lock (log) log.AppendLine($"move {e.Card.Name} {e.FromZone}->{e.ToZone}"); });
        f.EventBus.Subscribe<LifeChangedEvent>(e => { lock (log) log.AppendLine($"life {f.Alice.LifeTotal}/{f.Bob.LifeTotal}"); });
        f.ReplaceAliceAgent(Majik.Bot.BotSeat.Create(f.Alice, deck, seed));
        f.ReplaceBobAgent(Majik.Bot.BotSeat.Create(f.Bob,
            Majik.Bot.BotSeat.ConfigFor(deck, seed, "mcts") with { MaxMctsIterations = 20, MaxMctsBudgetMs = 600_000, SearchConcurrency = 1 }));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        await f.StartFullGameAsync(firstPlayerSlot: Majik.Bot.BotSeat.FirstPlayerSlot(seed), maxTurns: 4,
            ct: cts.Token, rng: new GameRandom(seed));
        await f.FullGameTask!;
        return log.ToString();
    }

    private static List<ICard> Cards(string deck) =>
        Majik.Bot.Decks.BotDeckCatalog.Get(deck).Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList();
}
