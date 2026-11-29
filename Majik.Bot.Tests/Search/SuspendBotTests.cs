using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Random;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// The built-in bot (<see cref="BotPlayerAgent"/>) suspends cards (CR 702.62)
/// in a real game, with deck-built cards, and they are cast when their last
/// time counter is removed.
/// </summary>
public sealed class SuspendBotTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck(params (string Name, int Count)[] cards) =>
        cards.SelectMany(c => Enumerable.Range(0, c.Count)
                .Select(_ => DeckCardShellBuilder.Build(Repo.GetByName(c.Name)
                    ?? throw new InvalidOperationException($"no card named {c.Name}"))))
            .ToList();

    // Bob plays lands only, so the game lasts until the suspended card is cast.
    private static async Task<List<(string Name, bool FromSuspend)>> PlayAsync(List<ICard> alice, string archetype, int turns)
    {
        var facade = GameFacade.Create("Alice", "Bob", alice, Deck(("Forest", 40)), cardRepo: Repo);
        facade.ReplaceAliceAgent(new BotPlayerAgent(
            facade.Alice, new BotConfig(archetype, Strategy: "heuristic", RandomSeed: 1)));
        facade.ReplaceBobAgent(new BotPlayerAgent(
            facade.Bob, new BotConfig("Default", Strategy: "heuristic", RandomSeed: 2)));
        var casts = new List<(string Name, bool FromSuspend)>();
        facade.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Controller, facade.Alice))
                lock (casts) casts.Add((e.Spell.Card.Name, (e.Spell as Majik.Core.Spells.Spell)?.WasCastFromSuspend == true));
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: turns, ct: cts.Token, rng: new GameRandom(7));
        await facade.FullGameTask!;
        return casts;
    }

    [Fact]
    public async Task Bot_SuspendsLivingEnd_AndItIsCastFromSuspend()
    {
        // Living End has no mana cost (CR 118.6): suspend is the only way to
        // play it from hand. Suspend 3—{2}{B}{B}.
        var casts = await PlayAsync(Deck(("Swamp", 24), ("Living End", 16)), "LivingEnd", 16);

        casts.Should().Contain(c => c.Name == "Living End" && c.FromSuspend,
            "the bot suspends Living End and it is cast as its last time counter is removed (CR 702.62a) ");
    }

    [Fact]
    public async Task Bot_SuspendsLotusBloom_ForNoMana()
    {
        // Lotus Bloom: Suspend 3—{0}.
        var casts = await PlayAsync(Deck(("Plains", 24), ("Lotus Bloom", 16)), "Default", 10);

        casts.Should().Contain(c => c.Name == "Lotus Bloom" && c.FromSuspend);
    }
}
