using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4804 / CR 118.9 — the bot is offered a printed alternative cost with its
/// other casts and pays it through the same prompts as a person: Neobrand
/// casts Allosaurus Rider without mana, a Shoal's exiled card is the one that
/// makes X what the spell needs, and a Shoal that would counter nothing is
/// not cast. Real games, the bot deciding everything.
/// </summary>
public sealed class BotCastsForAPrintedAlternativeCostTests
{
    private static TestGame Table(string archetype, bool botIsAlice, params string[] hand)
    {
        var game = new TestGame(
            alice: new(Deck: ["Forest", "Forest", "Forest"]),
            bob: new(Deck: ["Island", "Island", "Island"]));
        var bot = botIsAlice ? game.Alice : game.Bob;
        foreach (var name in hand) game.Place(bot, name, ZoneType.Hand);
        game.SetAgent(bot, BotSeat.Create(bot, archetype, 1));
        return game;
    }

    private static IEnumerable<string> Names(IZone zone) => zone.GetCards().Select(c => c.Name);

    [Fact]
    public async Task Neobrand_CastsAllosaurusRider_ByExilingTwoGreenCards_WithNoMana()
    {
        using var game = Table("Neobrand", botIsAlice: true,
            "Allosaurus Rider", "Autochthon Wurm", "Autochthon Wurm");

        await game.RunTurnAsync(game.Alice);

        Names(game.Alice.Zones.Battlefield).Should().Contain("Allosaurus Rider",
            "seven mana is out of reach on one land: the Rider is cast for its alternative cost");
        Names(game.Alice.Zones.Exile).Should().Equal("Autochthon Wurm", "Autochthon Wurm");
    }

    [Fact]
    public async Task Neobrand_ExilesTheWurmToNourishingShoal_ForFifteenLife()
    {
        using var game = Table("Neobrand", botIsAlice: true,
            "Nourishing Shoal", "Autochthon Wurm", "Generous Ent");

        await game.RunTurnAsync(game.Alice);

        Names(game.Alice.Zones.Exile).Should().Equal(new[] { "Autochthon Wurm" },
            "the card that defines X is the one with the greatest mana value");
        game.Alice.LifeTotal.Should().Be(35, "X is the Wurm's mana value, 15 (CR 107.3b)");
    }

    [Fact]
    public async Task TheBot_ExilesTheCardWhoseManaValueIsTheSpells_ToDisruptingShoal()
    {
        using var game = Table("AzoriusLotusBelcher", botIsAlice: false,
            "Disrupting Shoal", "Counterspell", "Opt");
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");

        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue();
        await game.ResolveAsync();

        Names(game.Bob.Zones.Exile).Should().Equal(new[] { "Opt" }, "Lightning Bolt's mana value is 1, and so is Opt's");
        game.Bob.LifeTotal.Should().Be(20, "the Bolt is countered");
        Names(game.Bob.Zones.Hand).Should().Contain("Counterspell");
    }

    [Fact]
    public async Task TheBot_DoesNotCastDisruptingShoal_WhenNoCardHasTheSpellsManaValue()
    {
        using var game = Table("AzoriusLotusBelcher", botIsAlice: false,
            "Disrupting Shoal", "Counterspell");
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");

        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue();
        await game.ResolveAsync();

        Names(game.Bob.Zones.Hand).Should().BeEquivalentTo(new[] { "Disrupting Shoal", "Counterspell" },
            "exiling the mana value 2 card would make X 2: the Bolt would not be countered");
        game.Bob.LifeTotal.Should().Be(17);
    }

    [Fact]
    public async Task TheBot_PayingMana_ChoosesTheXThatCounters()
    {
        using var game = Table("AzoriusLotusBelcher", botIsAlice: false, "Disrupting Shoal");
        for (var i = 0; i < 5; i++) game.Place(game.Bob, "Island");
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");

        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue();
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(20, "X is 1, the Bolt's mana value, not the 3 five Islands could pay");
        game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsTapped).Should().Be(3, "{1}{U}{U}");
    }

    [Fact]
    public async Task Neobrand_DoesNotCastNourishingShoal_ForNoLife()
    {
        using var game = Table("Neobrand", botIsAlice: true, "Nourishing Shoal", "Summoner's Pact", "Summoner's Pact");

        await game.RunTurnAsync(game.Alice);

        Names(game.Alice.Zones.Hand).Should().Contain("Nourishing Shoal",
            "the only green cards have mana value 0: X would be 0 and no life gained");
        game.Alice.LifeTotal.Should().Be(20);
    }

    /// <summary>Found by the full-game gate: a second counterspell cast in
    /// response to the bot's own first was aimed at that one (the top of the
    /// stack), which let the opposing spell resolve.</summary>
    [Fact]
    public async Task ASecondCounterspell_IsAimedAtTheOpposingSpell_NotAtTheBotsOwnFirst()
    {
        using var game = Table("AzoriusLotusBelcher", botIsAlice: false, "Daze", "Daze");
        game.Place(game.Bob, "Island");
        game.Place(game.Bob, "Island");
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");

        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue();
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(20, "the Bolt is countered: Alice has no {1} to pay");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
    }
}
