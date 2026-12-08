using FluentAssertions;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// CR 720.1 — while a player controls another, the controller makes the
/// choices. Engine code that looked the controlled player's agent up itself
/// skipped that; asking the game's channel does not (#4611).
/// </summary>
public sealed class ControlledPlayerChoicesTests
{
    [Fact]
    public void TheLegendRuleChoice_OfAControlledPlayer_IsMadeByTheController()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var first = game.Place(bob, "Thalia, Guardian of Thraben");
        var second = game.Place(bob, "Thalia, Guardian of Thraben");
        game.Services.ControlPlayers.GrantControl(alice, bob);
        game.Services.ControlPlayers.ConsumeControlFor(bob, out _).Should().BeTrue();
        game.Script(alice).QueueChoice(_ => [second]);
        game.Script(bob).QueueChoice(_ => [first]);

        game.CheckStateBasedActions();

        second.Zone.Should().Be(ZoneType.Battlefield, "Alice chooses what Bob keeps");
        first.Zone.Should().Be(ZoneType.Graveyard);
    }
}
