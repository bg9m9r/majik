using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4946 / CR 601.3 — the bot casts what a permission lets it cast from its
/// graveyard or the top of its library, paying what that permission asks. Real
/// games, the bot deciding everything.
/// </summary>
public sealed class BotCastsWhatAPermissionAllowsTests
{
    /// <summary>Alice is the bot. Her library is <paramref name="library"/>,
    /// top first: the turn draws the first card.</summary>
    private static TestGame Table(params string[] library)
    {
        var game = new TestGame(bob: new(Deck: ["Island", "Island", "Island"]));
        foreach (var name in library) game.Place(game.Alice, name, ZoneType.Library);
        game.SetAgent(game.Alice, BotSeat.Create(game.Alice, "Burn", 1));
        return game;
    }

    [Fact]
    public async Task UnderLurrus_TheBotCastsAPermanentFromItsGraveyard()
    {
        using var game = Table("Wastes", "Wastes");
        game.Place(game.Alice, "Lurrus of the Dream-Den");
        game.Place(game.Alice, "Forest");
        game.Place(game.Alice, "Forest");
        var bears = game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);

        await game.RunTurnAsync(game.Alice);

        bears.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task UnderBolassCitadel_TheBotCastsTheTopCard_PayingLife()
    {
        using var game = Table("Wastes", "Grizzly Bears", "Wastes");
        game.Place(game.Alice, "Bolas's Citadel");
        var bears = game.Alice.Zones.Library.GetCards().Single(c => c.Name == "Grizzly Bears");

        await game.RunTurnAsync(game.Alice);

        bears.Zone.Should().Be(ZoneType.Battlefield, "no mana is needed: the cost is 2 life");
        game.Alice.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task UnderMysticForge_TheBotCastsAnArtifactFromTheTopOfItsLibrary()
    {
        using var game = Table("Wastes", "Steel Overseer", "Wastes");
        game.Place(game.Alice, "Mystic Forge");
        game.Place(game.Alice, "Mountain");
        game.Place(game.Alice, "Mountain");
        var overseer = game.Alice.Zones.Library.GetCards().Single(c => c.Name == "Steel Overseer");

        await game.RunTurnAsync(game.Alice);

        overseer.Zone.Should().Be(ZoneType.Battlefield);
    }

    // #3925 — the bot does not pay its last life, here Festival of Embers' 1.
    [Theory]
    [InlineData(20, ZoneType.Exile, 19)]
    [InlineData(1, ZoneType.Graveyard, 1)]
    public async Task UnderFestivalOfEmbers_TheBotDoesNotPayItsLastLife(int life, ZoneType boltEndsIn, int lifeAfter)
    {
        using var game = Table("Wastes", "Wastes");
        game.Place(game.Alice, "Festival of Embers");
        game.Place(game.Alice, "Mountain");
        game.Alice.LoseLife(20 - life);
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Graveyard);

        await game.RunTurnAsync(game.Alice);

        bolt.Zone.Should().Be(boltEndsIn);
        game.Alice.LifeTotal.Should().Be(lifeAfter);
    }

    // CR 601.2b, 601.2e: there is mana for X = 6, but the permission allows
    // mana value 2 only. The bot chooses the X the cast will accept.
    [Fact]
    public async Task UnderLurrus_TheBotCastsAnXSpellAtTheLargestXThePermissionAllows()
    {
        using var game = Table("Wastes", "Wastes");
        game.Place(game.Alice, "Lurrus of the Dream-Den");
        for (var i = 0; i < 6; i++) game.Place(game.Alice, "Forest");
        var bears = game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var endless = (Permanent)game.Place(game.Alice, "Endless One", ZoneType.Graveyard);

        await game.RunTurnAsync(game.Alice);

        endless.Zone.Should().Be(ZoneType.Battlefield);
        endless.GetEffectivePower().Should().Be(2);
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }
}
