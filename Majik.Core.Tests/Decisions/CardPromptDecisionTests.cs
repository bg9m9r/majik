using FluentAssertions;
using Majik.Core.Keywords;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// #5173 — a card's own prompts are asked through the game's decisions channel.
/// </summary>
public sealed class CardPromptDecisionTests
{
    /// <summary>CR 720.1 — Kozilek's Command looked the target player's agent
    /// up itself, so a controlled player scried for themselves.</summary>
    [Fact]
    public async Task KozileksCommand_TheScryOfAControlledPlayer_IsDecidedByTheController()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var command = game.Place(alice, "Kozilek's Command", ZoneType.Hand);
        var first = game.Place(bob, "Forest", ZoneType.Library);
        var second = game.Place(bob, "Island", ZoneType.Library);
        var third = game.Place(bob, "Swamp", ZoneType.Library);
        game.Services.ControlPlayers.GrantControl(alice, bob);
        game.Services.ControlPlayers.ConsumeControlFor(bob, out _).Should().BeTrue();
        game.AddMana(alice, "CCCC");
        game.Script(alice).QueueModes(0, 1);
        game.Script(alice).QueueX(2);
        game.Script(alice).QueueScryDecision(new ScryAction.ScryDecision(ToBottom: [first, second], TopOrder: []));
        game.Script(bob).QueueScryDecision(new ScryAction.ScryDecision(ToBottom: [], TopOrder: [first, second]));

        (await game.CastAsync(alice, command, alice, bob)).Should().BeTrue();
        await game.ResolveAsync();

        bob.Zones.Hand.GetCards().Should().Equal([third], "Alice put both cards Bob looked at on the bottom");
        bob.Zones.Library.GetCards().Should().Equal(first, second);
    }
}
