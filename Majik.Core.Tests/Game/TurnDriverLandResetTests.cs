using FluentAssertions;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

public class TurnDriverLandResetTests
{
    [Fact]
    public async Task LandDropTracker_ResetsOnNewTurn()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        var tracker = game.Services.LandDrops;
        tracker.RecordLandPlayed(alice); // pretend she already played one
        tracker.DropsUsedThisTurn(alice).Should().Be(1);

        // Seed minimal libraries.
        foreach (var p in game.Players)
        {
            for (var i = 0; i < 5; i++)
            {
                game.Place(p, "Mountain", ZoneType.Library);
            }
        }

        game.SetAgent(alice, new DeterministicBotAgent());
        game.SetAgent(bob, new DeterministicBotAgent());

        await game.RunTurnAsync(alice, turn: 2);

        tracker.DropsUsedThisTurn(alice).Should().Be(0);
    }
}
