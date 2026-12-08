using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Random;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4056 — an uncrewed Vehicle is not a creature, so the client's bot has to
/// crew it to attack, and then declare the Vehicle (which is not the Creature
/// class) as an attacker.
/// </summary>
public sealed class BotCrewsAndAttacksWithAVehicleTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck(params (string Name, int Count)[] cards) =>
        cards.SelectMany(c => Enumerable.Range(0, c.Count)
                .Select(_ => DeckCardShellBuilder.Build(Repo.GetByName(c.Name)
                    ?? throw new InvalidOperationException($"no card named {c.Name}"))))
            .ToList();

    [Fact]
    public async Task ABot_CrewsSmugglersCopter_AndAttacksWithIt()
    {
        var facade = GameFacade.Create("Alice", "Bob",
            Deck(("Mountain", 20), ("Smuggler's Copter", 10), ("Raging Goblin", 10)),
            Deck(("Island", 40)), cardRepo: Repo);
        facade.ReplaceAliceAgent(BotSeat.Create(facade.Alice, "Default", 1));
        facade.ReplaceBobAgent(BotSeat.Create(facade.Bob, "Default", 2));
        var copterAttacks = 0;
        facade.EventBus.Subscribe<CreatureAttacksEvent>(e =>
        {
            if (e.Attacker.Name == "Smuggler's Copter") Interlocked.Increment(ref copterAttacks);
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 16, ct: cts.Token, rng: new GameRandom(7));
        await facade.FullGameTask!;

        copterAttacks.Should().BeGreaterThan(0);
    }
}
