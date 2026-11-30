using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #3928 — CR 400.7: each zone change makes exactly one new object. Effects
/// that track a permanent compare <see cref="Card.ZoneChangeCount"/> with the
/// count they were created for, so the count must go up by exactly one per
/// zone change. A double bump would make an effect lose its object without a
/// move, and a move with no bump would let an effect follow the card.
///
/// <para>In real games over many decks, at every announced move of a card
/// (<see cref="CardMovedEvent"/>): the card is in the zone announced, and when
/// its previous announced move ended in the zone this one starts from (no move
/// in between), the count went up by exactly one. When the path is broken, a
/// move in between was not announced (#3929, direct adds that skip the
/// funnel); those are reported, not failed here, and each still bumped the
/// count, which the jump shows.</para>
/// </summary>
[Collection(HandlerHookCollection.Name)]
public sealed class EveryZoneChangeMakesOneNewObjectTests(ITestOutputHelper output)
{
    [Fact]
    public async Task EveryMove_BumpsTheZoneChangeCount_ExactlyOnce()
    {
        var decks = new[] { "Yawg", "Burn", "Affinity", "EsperBlink", "AzoriusBlink", "LivingEnd", "GrixisReanimator", "GoryoVengeance", "EldraziTron", "DomainZoo" };
        var wrong = new List<string>();
        var unannounced = new List<string>();
        var moves = 0;
        var checkedMoves = 0;
        for (var i = 0; i < decks.Length; i++)
        {
            var game = new GateGame(decks[i], decks[(i + 4) % decks.Length], i + 1);
            var last = new Dictionary<Card, (int Count, Majik.Core.Zones.ZoneType To)>(ReferenceEqualityComparer.Instance);
            await FullGameGateRunner.RunAsync(game, 30, TimeSpan.FromSeconds(90), facade =>
                facade.EventBus.Subscribe<CardMovedEvent>(e =>
                {
                    if (e.Card is not Card card || card is Permanent { IsToken: true }) return;
                    lock (wrong)
                    {
                        moves++;
                        if (card.Zone != e.ToZone)
                            wrong.Add($"{game}: {card.Name} announced {e.FromZone}->{e.ToZone} but is in {card.Zone}");
                        if (last.TryGetValue(card, out var before))
                        {
                            var jump = card.ZoneChangeCount - before.Count;
                            if (before.To == e.FromZone)
                            {
                                checkedMoves++;
                                if (jump != 1)
                                    wrong.Add($"{game}: {card.Name} {e.FromZone}->{e.ToZone}: count went up by {jump}");
                            }
                            else
                            {
                                if (jump < 2)
                                    wrong.Add($"{game}: {card.Name} moved {before.To}->{e.FromZone} unannounced, but the count went up by {jump - 1} for it");
                                unannounced.Add($"{before.To}->{e.FromZone} ({card.Name})");
                            }
                        }
                        last[card] = (card.ZoneChangeCount, e.ToZone);
                    }
                }));
        }

        foreach (var u in unannounced.Distinct()) output.WriteLine($"unannounced (#3929): {u}");
        wrong.Distinct().Should().BeEmpty("every zone change bumps the count exactly once (CR 400.7)");
        checkedMoves.Should().BeGreaterThan(100, "the games moved many cards along unbroken paths");
    }
}
