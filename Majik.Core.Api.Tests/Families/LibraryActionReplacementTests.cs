using FluentAssertions;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

public sealed class LibraryActionReplacementTests
{
    [Theory]
    [InlineData("Kenessos, Priest of Thassa", 2, 1)]
    [InlineData("Eligeth, Crossroads Augur", 0, 2)]
    public async Task OptObeysScryReplacement(string permanent, int scry, int draws)
    {
        var deck = new TestSeat(Deck: ["Mountain", "Island", "Swamp", "Forest"]);
        using var game = new TestGame(deck, bob: deck);
        game.Place(game.Alice, permanent);
        var scries = game.Record<KeywordActionEvent>();
        var cards = game.Record<CardDrawnEvent>();
        var opt = game.Place(game.Alice, "Opt", ZoneType.Hand);
        game.AddMana(game.Alice, "U");

        (await game.CastAsync(game.Alice, opt)).Should().BeTrue();
        await game.ResolveAsync();

        cards.Should().HaveCount(draws);
        if (scry == 0) scries.Should().BeEmpty();
        else scries.Should().ContainSingle(e => e.Action == KeywordActionFamilies.Scry && e.Amount == scry);
    }
}
