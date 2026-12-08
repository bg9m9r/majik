using FluentAssertions;
using Majik.Core.Events;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4779 — bot seats at the start of a game of two to five players: they
/// mulligan in turn order (CR 103.5), keep seven after the free mulligan of a
/// multiplayer game (CR 103.5c) and then take their turns round the table.
/// </summary>
public class BotsStartAMultiplayerGameTests
{
    /// <summary>Land-light, so the bots ship a good share of their hands.</summary>
    private static TestSeat Deck() => new(Deck: Enumerable.Repeat("Mountain", 9)
        .Concat(Enumerable.Repeat("Goblin Guide", 31)).ToArray());

    private static TestGame Table(int seats, int seed)
    {
        var game = new TestGame(
            alice: Deck(), bob: Deck(),
            carol: seats > 2 ? Deck() : null,
            dave: seats > 3 ? Deck() : null,
            erin: seats > 4 ? Deck() : null,
            seed: seed);
        foreach (var (player, i) in game.Players.Select((p, i) => (p, i)))
        {
            game.SetAgent(player, BotSeat.Create(player, "Default", seed + i));
        }
        return game;
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    [InlineData(4, 1)]
    [InlineData(5, 1)]
    public async Task Bots_MulliganInTurnOrder_AndPayOnlyForMulligansAfterTheFreeOnes(int seats, int free)
    {
        var mulligans = 0;
        var paid = 0;
        for (var seed = 1; seed <= 8; seed++)
        {
            using var game = Table(seats, seed);
            var shuffles = game.Record<LibraryShuffledEvent>();

            await game.PlayFromStartAsync(game.Bob, turns: 0);

            var taken = shuffles.Where(s => s.Reason == "mulligan").Select(s => s.Player).ToList();
            var turnOrder = Enumerable.Range(0, seats).Select(i => game.Players[(1 + i) % seats]).ToList();
            taken.Distinct().Should().Equal(turnOrder.Where(taken.Contains), "CR 103.5: in turn order from the starting player");
            foreach (var player in game.Players)
            {
                var count = taken.Count(p => ReferenceEquals(p, player));
                var owed = Math.Max(0, count - free);
                player.Zones.Hand.GetCards().Should().HaveCount(7 - owed,
                    $"{player.Name} took {count} mulligan(s) with seed {seed}; CR 103.5c makes {free} free");
                mulligans += count;
                paid += owed;
            }
        }

        mulligans.Should().BeGreaterThan(0, "the test needs a bot that mulligans");
        if (free == 0) paid.Should().Be(mulligans);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Bots_PlayARoundOfTurns_FromTheStart(int seats)
    {
        using var game = Table(seats, seed: 3);
        var turns = game.Record<TurnStartedEvent>();

        var result = await game.PlayFromStartAsync(game.Carol, turns: seats);

        result.TurnsPlayed.Should().Be(seats);
        turns.Select(t => t.Player.Name).Should().Equal(
            Enumerable.Range(0, seats).Select(i => game.Players[(2 + i) % seats].Name));
    }
}
