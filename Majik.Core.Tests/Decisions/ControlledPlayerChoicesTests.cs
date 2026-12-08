using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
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

    /// <summary>A cost asked while something resolves: the controller of the
    /// payer says whether it is paid.</summary>
    [Fact]
    public async Task WhetherAControlledPlayerPays_IsSaidByTheController()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var controller = new Paying();
        var controlled = new Paying();
        game.SetAgent(alice, controller);
        game.SetAgent(bob, controlled);
        game.Services.ControlPlayers.GrantControl(alice, bob);
        game.Services.ControlPlayers.ConsumeControlFor(bob, out _).Should().BeTrue();
        using var scope = game.Game.EnterScope();

        var paid = await ResolutionPayment.TryPayAsync(
            PaymentOffer.LoseUnless(bob, ManaCost.Zero, source: null),
            ResolutionContext.For(alice, agent: null, game: null, chosenTargets: null, CancellationToken.None));

        paid.Should().BeTrue();
        controller.Asked.Should().Be(1);
        controlled.Asked.Should().Be(0);
    }

    private sealed class Paying : StubAgent, IPlayerAgent
    {
        public int Asked { get; private set; }

        public Task<bool> ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult(true);
        }
    }
}
