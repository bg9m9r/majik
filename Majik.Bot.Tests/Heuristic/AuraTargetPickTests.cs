using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests.Heuristic;

/// <summary>
/// #4191: the bot casts an Aura in a real game and picks what to enchant
/// (CR 303.4a). An Aura that helps the enchanted permanent goes on the bot's
/// own; one that harms it goes on an opponent's. A whole turn, the bot
/// deciding everything.
/// </summary>
public sealed class AuraTargetPickTests
{
    private static TestGame Table(string aura, string land, int lands)
    {
        var game = new TestGame(
            alice: new(Deck: [land, land, land]),
            bob: new(Deck: [land, land, land]));
        game.Place(game.Bob, "Grizzly Bears");
        game.Place(game.Alice, "Grizzly Bears");
        game.Place(game.Alice, aura, ZoneType.Hand);
        for (var i = 0; i < lands; i++) game.Place(game.Alice, land);
        game.SetAgent(game.Alice, BotSeat.Create(game.Alice, "Default", 1));
        return game;
    }

    private static Permanent Bears(Majik.Core.Players.Player p) =>
        (Permanent)p.Zones.Battlefield.GetCards().Single(c => c.Name == "Grizzly Bears");

    [Fact]
    public async Task AHelpfulAura_GoesOnTheBotsOwnCreature()
    {
        using var game = Table("Madcap Skills", "Mountain", lands: 2);

        await game.RunTurnAsync(game.Alice);

        var aura = (Permanent)game.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == "Madcap Skills");
        aura.AttachedTo.Should().BeSameAs(Bears(game.Alice), "+3/+0 and menace help the creature");
    }

    [Fact]
    public async Task AHarmfulAura_GoesOnTheOpponentsCreature()
    {
        using var game = Table("Dead Weight", "Swamp", lands: 1);

        await game.RunTurnAsync(game.Alice);

        game.Bob.Zones.Graveyard.GetCards().Select(c => c.Name).Should().Contain("Grizzly Bears", "-2/-2 on the opponent's 2/2");
        game.Alice.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Contain("Grizzly Bears");
    }
}
