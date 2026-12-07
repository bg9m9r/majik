using FluentAssertions;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4166 — the bot is offered ninjutsu (CR 702.49) with its other
/// activations and scores the swap (<c>ActivatedAbilityPolicy</c>): it takes
/// it when the card in hand is the better attacker, and passes when it is not.
/// A whole turn of a real game, the bot deciding everything.
/// </summary>
public sealed class BotUsesNinjutsuTests
{
    private static TestGame Table(string attacker, string inHand, int swamps)
    {
        var game = new TestGame(
            alice: new(Deck: ["Swamp", "Swamp", "Swamp"]),
            bob: new(Deck: ["Swamp", "Swamp", "Swamp"]));
        game.Place(game.Alice, attacker);
        game.Place(game.Alice, inHand, ZoneType.Hand);
        for (var i = 0; i < swamps; i++) game.Place(game.Alice, "Swamp");
        game.SetAgent(game.Alice, BotSeat.Create(game.Alice, "Default", 1));
        return game;
    }

    // Memnite (1/1) is unblocked; Ninja of the New Moon (6/3, ninjutsu {3}{B})
    // cannot be cast from four lands (three and the turn's land) but can take Memnite's place.
    [Fact]
    public async Task TheBotSwapsAWeakUnblockedAttackerForTheNinja()
    {
        using var game = Table("Memnite", "Ninja of the New Moon", swamps: 3);

        await game.RunTurnAsync(game.Alice);

        game.Alice.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Contain("Ninja of the New Moon");
        game.Bob.LifeTotal.Should().Be(14, "the Ninja dealt its 6 in Memnite's place");
    }

    // Colossal Dreadmaw (6/6 trample) is unblocked; Dokuchi Shadow-Walker
    // (5/5, ninjutsu {3}{B}) would deal less: the bot keeps its attacker.
    [Fact]
    public async Task TheBotKeepsAStrongerAttacker()
    {
        using var game = Table("Colossal Dreadmaw", "Dokuchi Shadow-Walker", swamps: 3);

        await game.RunTurnAsync(game.Alice);

        game.Alice.Zones.Hand.GetCards().Select(c => c.Name).Should().Contain("Dokuchi Shadow-Walker");
        game.Bob.LifeTotal.Should().Be(14, "Colossal Dreadmaw dealt its 6");
    }
}
