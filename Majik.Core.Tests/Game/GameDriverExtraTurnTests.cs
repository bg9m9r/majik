using FluentAssertions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.TestSupport;
using Xunit;

public class GameDriverExtraTurnTests
{
    // Focused unit-style test against the ExtraTurnQueue exposed via
    // GameDriver. Full end-to-end GameDriver wiring (libraries, agents,
    // etc.) is covered elsewhere; this test isolates the new property.

    [Fact]
    public void GameDriver_ExposesExtraTurnQueue_ForEffectIntegration()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var driver = TestDriver(game);

        driver.ExtraTurns.Should().NotBeNull();
        driver.ExtraTurns.Pending.Should().Be(0);

        driver.ExtraTurns.EnqueueExtraTurn(alice);
        driver.ExtraTurns.Pending.Should().Be(1);
    }

    private static GameDriver TestDriver(TestGame game) =>
        game.Game.Drive(game.Players.ToDictionary<Player, Player, Majik.Core.Players.Agents.IPlayerAgent>(
            p => p, p => new Majik.Core.Players.Agents.DeterministicBotAgent()));
}
