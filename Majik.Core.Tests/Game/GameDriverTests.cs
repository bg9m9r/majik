using FluentAssertions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game;

public class GameDriverTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public async Task RunGameAsync_BothBotsPass_RunsMaxTurns_NoExceptions()
    {
        Seed(_game, _alice, 30);
        Seed(_game, _bob, 30);
        var driver = NewDriver();

        var result = await driver.RunGameAsync(maxTurns: 4);

        result.TurnsPlayed.Should().Be(4);
        result.Winner.Should().BeNull();
    }

    [Fact]
    public async Task RunGameAsync_PlayerAt0Life_EndsGame()
    {
        _bob.LoseLife(20); // Bob already at 0 — SBA will tag him on first check
        Seed(_game, _alice, 10);
        Seed(_game, _bob, 10);
        var driver = NewDriver();

        var result = await driver.RunGameAsync(maxTurns: 10);

        result.Winner.Should().BeSameAs(_alice);
        result.TurnsPlayed.Should().BeLessThanOrEqualTo(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RunGameAsync_ExplicitStartingPlayer_TakesFirstTurn_RegardlessOfRng(int slot)
    {
        // CR 103.2 / 103.4 / 103.7 — when the starting player has already
        // been decided upstream (die roll + play/draw choice), the driver
        // MUST honour it rather than re-rolling. We assert this across many
        // RNG seeds: with the random fallback the engine would pick the
        // wrong seat for roughly half the seeds, so a single mismatch fails.
        for (var seed = 0; seed < 40; seed++)
        {
            using var game = new TestGame();
            var alice = game.Alice;
            var bob = game.Bob;
            Seed(game, alice, 30);
            Seed(game, bob, 30);

            var driver = game.Game.Drive(
                new Dictionary<Player, IPlayerAgent>
                {
                    [alice] = new DeterministicBotAgent(),
                    [bob] = new DeterministicBotAgent(),
                },
                rng: new GameRandom(seed));

            var expected = slot == 0 ? alice : bob;
            var result = await driver.RunGameAsync(maxTurns: 1, startingPlayerIndex: slot);

            result.StartingPlayer.Should().BeSameAs(expected,
                because: $"slot {slot} was specified explicitly (seed {seed})");
        }
    }

    private GameDriver NewDriver()
    {
        return _game.Game.Drive(
            new Dictionary<Player, IPlayerAgent>
            {
                [_alice] = new DeterministicBotAgent(),
                [_bob] = new DeterministicBotAgent(),
            });
    }

    private static void Seed(TestGame game, Player p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            game.Place(p, "Mountain", ZoneType.Library);
        }
    }
}
