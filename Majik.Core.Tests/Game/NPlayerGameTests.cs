using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

public class NPlayerGameTests
{
    [Fact]
    public async Task FourPlayerGame_RunsThreeTurns_NoExceptions()
    {
        // Four seats at 40 life: TestGame stops at three, so the game is
        // built by GameBuilder itself.
        var seats = Enumerable.Range(0, 4)
            .Select(i => new SeatSetup($"P{i}", System.Array.Empty<Majik.Core.Cards.ICard>(), null, 40))
            .ToList();
        var game = GameBuilder.Build(new GameSetup(seats, EmbeddedCardRepository.Shared, new GameOptions()));
        var players = game.Players;

        var agents = players.ToDictionary(
            p => p, p => (IPlayerAgent)new DeterministicBotAgent());

        foreach (var p in players)
        {
            for (var i = 0; i < 30; i++)
                game.Place(p, game.CreateCard(p, "Mountain"), ZoneType.Library);
        }

        var driver = game.Drive(agents, new GameRandom(7));

        var result = await driver.RunGameAsync(maxTurns: 3);

        result.TurnsPlayed.Should().Be(3);
        result.StartingPlayer.Should().NotBeNull();
        players.Should().Contain(result.StartingPlayer!);
    }

    [Fact]
    public async Task ThreePlayer_PriorityLoop_AllPassEndsRound()
    {
        var game = new TestGame(carol: new());
        var stack = game.Services.Stack;
        foreach (var p in game.Players) game.SetAgent(p, new DeterministicBotAgent());

        await game.ResolveAsync();

        stack.IsEmpty.Should().BeTrue();
    }
}
