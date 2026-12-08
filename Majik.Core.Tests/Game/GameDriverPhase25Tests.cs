using FluentAssertions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

public class GameDriverPhase25Tests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public async Task RunGameAsync_DealsSevenCardHand_AfterMulligan()
    {
        Seed(_game, _alice, 30);
        Seed(_game, _bob, 30);
        var driver = NewDriver(rngSeed: 1);

        await driver.RunGameAsync(maxTurns: 1);

        _alice.Zones.Hand.Count.Should().Be(7);
        _bob.Zones.Hand.Count.Should().Be(7);
    }

    [Fact]
    public async Task SameSeed_ProducesSameStartingPlayer()
    {
        Seed(_game, _alice, 30);
        Seed(_game, _bob, 30);
        var r1 = await NewDriver(rngSeed: 42).RunGameAsync(maxTurns: 1);

        // Reset for second run
        var game2 = new TestGame();
        var alice2 = game2.Alice;
        var bob2 = game2.Bob;
        Seed(game2, alice2, 30);
        Seed(game2, bob2, 30);
        var driver2 = game2.Game.Drive(
            new Dictionary<Player, IPlayerAgent>
            {
                [alice2] = new DeterministicBotAgent(),
                [bob2] = new DeterministicBotAgent(),
            },
            new GameRandom(42));
        var r2 = await driver2.RunGameAsync(maxTurns: 1);

        r2.StartingPlayer!.Name.Should().Be(r1.StartingPlayer!.Name);
    }

    private GameDriver NewDriver(int rngSeed)
    {
        return _game.Game.Drive(
            new Dictionary<Player, IPlayerAgent>
            {
                [_alice] = new DeterministicBotAgent(),
                [_bob] = new DeterministicBotAgent(),
            },
            new GameRandom(rngSeed));
    }

    private static void Seed(TestGame game, Player p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            game.Place(p, "Mountain", ZoneType.Library);
        }
    }
}
