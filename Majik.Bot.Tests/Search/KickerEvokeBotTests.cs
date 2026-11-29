using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// The built-in bot (<see cref="BotPlayerAgent"/>) casts spells kicked
/// (CR 702.33) and creatures for their evoke cost (CR 702.74) in a real game,
/// with deck-built cards.
/// </summary>
public sealed class KickerEvokeBotTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck(params (string Name, int Count)[] cards) =>
        cards.SelectMany(c => Enumerable.Range(0, c.Count)
                .Select(_ => DeckCardShellBuilder.Build(Repo.GetByName(c.Name)
                    ?? throw new InvalidOperationException($"no card named {c.Name}"))))
            .ToList();

    private static GameFacade Game(List<ICard> alice, List<ICard> bob)
    {
        var facade = GameFacade.Create("Alice", "Bob", alice, bob, cardRepo: Repo);
        facade.ReplaceAliceAgent(new BotPlayerAgent(
            facade.Alice, new BotConfig("AzoriusControl", Strategy: "heuristic", RandomSeed: 1)));
        facade.ReplaceBobAgent(new BotPlayerAgent(
            facade.Bob, new BotConfig("Default", Strategy: "heuristic", RandomSeed: 2)));
        return facade;
    }

    [Fact]
    public async Task Bot_CastsOrimsChantKicked_WhenItCanPayTheKicker()
    {
        var facade = Game(
            Deck(("Plains", 20), ("Orim's Chant", 20)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)));
        var casts = new List<(string Name, bool Kicked)>();
        facade.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Controller, facade.Alice))
                lock (casts) casts.Add((e.Spell.Card.Name, ((Card)e.Spell.Card).WasKicked));
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(maxTurns: 8, ct: cts.Token, rng: new GameRandom(7));
        await facade.FullGameTask!;

        casts.Should().Contain(c => c.Name == "Orim's Chant" && c.Kicked,
            "with two Plains the bot pays the kicker {W} with the mana cost {W} (CR 601.2f)");
    }

    [Fact]
    public async Task Bot_EvokesSolitude_ToExileAnOpposingCreature()
    {
        var facade = Game(
            Deck(("Plains", 14), ("Solitude", 13), ("Path to Exile", 13)),
            Deck(("Forest", 20), ("Grizzly Bears", 20)));
        var evoked = 0;
        facade.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (e.Card is Creature { Name: "Solitude", EvokeWasPaid: true } && e.ToZone == ZoneType.Battlefield)
                Interlocked.Increment(ref evoked);
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(maxTurns: 8, ct: cts.Token, rng: new GameRandom(7));
        await facade.FullGameTask!;

        evoked.Should().BeGreaterThan(0, "the bot evokes Solitude (CR 702.74a) when the opponent has a creature");
        facade.Alice.Zones.Exile.GetCards().Should().Contain(c => c.Name == "Solitude" || c.Name == "Path to Exile",
            "a white card was exiled from hand to pay the evoke cost");
    }
}
