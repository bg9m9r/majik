using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Xunit;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #3928 — CR 400.7: each zone change makes exactly one new object. Effects
/// that track a permanent compare <see cref="Card.ZoneChangeCount"/> with the
/// count they were created for, so the count must go up by exactly one per
/// move: a double bump would make an "its next battlefield object" effect miss
/// the permanent, and a move without a bump would let an effect follow the card.
/// In real games over many decks, every announced move finds the count one
/// above the count at the card's previous announced move, and a move that is
/// not announced shows up as a gap at the next one.
/// </summary>
[Collection(HandlerHookCollection.Name)]
public sealed class EveryZoneChangeMakesOneNewObjectTests
{
    [Fact]
    public async Task EveryMove_BumpsTheZoneChangeCount_ExactlyOnce()
    {
        var decks = new[] { "Yawg", "Burn", "Affinity", "EsperBlink", "AzoriusBlink", "LivingEnd", "GrixisReanimator", "GoryoVengeance", "EldraziTron", "DomainZoo" };
        var gaps = new List<string>();
        var moves = 0;
        for (var i = 0; i < decks.Length; i++)
        {
            var game = new GateGame(decks[i], decks[(i + 4) % decks.Length], i + 1);
            var last = new Dictionary<Card, (int Count, string Move)>(ReferenceEqualityComparer.Instance);
            await FullGameGateRunner.RunAsync(game, 30, TimeSpan.FromSeconds(90), facade =>
                facade.EventBus.Subscribe<CardMovedEvent>(e =>
                {
                    if (e.Card is not Card card || card.IsToken) return;
                    var move = $"{e.FromZone}->{e.ToZone}";
                    lock (gaps)
                    {
                        moves++;
                        if (last.TryGetValue(card, out var before) && card.ZoneChangeCount != before.Count + 1)
                            gaps.Add($"{game}: {card.Name} {before.Move} then {move}: count {before.Count} -> {card.ZoneChangeCount}");
                        last[card] = (card.ZoneChangeCount, move);
                    }
                }));
        }

        moves.Should().BeGreaterThan(500, "the games moved many cards");
        gaps.Distinct().Should().BeEmpty("every zone change is one new object (CR 400.7), announced once");
    }
}
