using System.Collections.Concurrent;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4259 — the bot sizes X from the mana it may spend on that spell (CR
/// 106.6, 601.2f-h). Eldrazi Temple's {C}{C} may be spent only on colorless
/// Eldrazi spells and abilities; Walking Ballista is a colorless artifact
/// creature but not an Eldrazi, so only the Wastes pay for it. When the X
/// choice counts the Temple's mana, the bot chooses an X it cannot pay and
/// the cast is reversed at payment. Real bot-vs-bot games, both seats
/// starting with Eldrazi Temples and a Wastes already in play.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BotSizesXWithSpendableManaTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck() =>
        Enumerable.Repeat("Eldrazi Temple", 4)
            .Concat(Enumerable.Repeat("Wastes", 24))
            .Concat(Enumerable.Repeat("Walking Ballista", 32))
            .Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!)).ToList();

    private static void PutFromLibrary(GameFacade f, Majik.Core.Players.Player p, string name)
    {
        var card = p.Zones.Library.GetCards().First(c => c.Name == name);
        p.Zones.Library.RemoveCard(card);
        StartingPosition.Put(f, p, card, ZoneType.Battlefield);
    }

    [Fact]
    public async Task WithEldraziTempleInPlay_TheBotsWalkingBallistaIsNeverReversed()
    {
        var seeds = Enumerable.Range(1, 6).ToList();
        var reversed = new ConcurrentBag<string>();
        var reasons = new ConcurrentBag<string>();
        var ballistas = 0;

        await Parallel.ForEachAsync(seeds, new ParallelOptions { MaxDegreeOfParallelism = 3 }, async (seed, _) =>
        {
            var facade = GameFacade.Create("A", "B", Deck(), Deck(), cardRepo: Repo);
            facade.ReplaceAliceAgent(BotCastsUnderCostModifiersTests.Reasons.Wrap(Majik.Bot.BotSeat.Create(facade.Alice, "Eldrazi", seed), reasons));
            facade.ReplaceBobAgent(BotCastsUnderCostModifiersTests.Reasons.Wrap(Majik.Bot.BotSeat.Create(facade.Bob, "Eldrazi", seed), reasons));
            foreach (var p in new[] { facade.Alice, facade.Bob })
            {
                PutFromLibrary(facade, p, "Eldrazi Temple");
                PutFromLibrary(facade, p, "Eldrazi Temple");
                PutFromLibrary(facade, p, "Wastes");
            }

            var onStack = new HashSet<ICard>();
            facade.EventBus.Subscribe<SpellCastEvent>(e =>
            {
                lock (onStack) onStack.Remove(e.Spell.Card);
                if (e.Spell.Card.Name == "Walking Ballista") Interlocked.Increment(ref ballistas);
            });
            facade.EventBus.Subscribe<CardMovedEvent>(e =>
            {
                lock (onStack)
                {
                    if (e.ToZone == ZoneType.Stack) onStack.Add(e.Card);
                    else if (e.FromZone == ZoneType.Stack && onStack.Remove(e.Card))
                        reversed.Add($"seed {seed}: {e.Card.Name}");
                }
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                await facade.StartFullGameAsync(firstPlayerSlot: Majik.Bot.BotSeat.FirstPlayerSlot(seed), maxTurns: 6,
                    ct: cts.Token, rng: new GameRandom(seed));
                await facade.FullGameTask!;
            }
            catch (OperationCanceledException) { }
        });

        foreach (var r in reversed.OrderBy(r => r, StringComparer.Ordinal)) output.WriteLine(r);
        foreach (var r in reasons.Distinct().OrderBy(r => r, StringComparer.Ordinal)) output.WriteLine("reason: " + r);
        reversed.Should().BeEmpty("the bot's X counts only mana it may spend on Walking Ballista (CR 106.6, 601.2f)");
        ballistas.Should().BeGreaterThan(0, "the bots cast Walking Ballista");
        reasons.Where(r => r.Contains("mana payment failed", StringComparison.Ordinal)).Should().BeEmpty();
    }
}
