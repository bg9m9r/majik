using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Keywords;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4888 — the lines printed beside a keyword action a family proves, on cards
/// that are fully proved once these are: "This land enters tapped." of the
/// surveil lands, "Draw a card." after a cantrip's action, and Hard Evidence's
/// Crab.
/// </summary>
public sealed class LinesBesideKeywordActionsInAGameTests
{
    [Theory]
    [Validates("Commercial District", 1)]
    [Validates("Hedge Maze", 1)]
    [Validates("Lush Portico", 1)]
    [Validates("Meticulous Archive", 1)]
    [Validates("Raucous Theater", 1)]
    [Validates("Shadowy Backstreet", 1)]
    [Validates("Thundering Falls", 1)]
    [Validates("Undercity Sewers", 1)]
    [InlineData("Commercial District")]
    [InlineData("Hedge Maze")]
    [InlineData("Lush Portico")]
    [InlineData("Meticulous Archive")]
    [InlineData("Raucous Theater")]
    [InlineData("Shadowy Backstreet")]
    [InlineData("Thundering Falls")]
    [InlineData("Undercity Sewers")]
    public async Task ASurveilLand_EntersTapped(string name)
    {
        using var game = new TestGame(new TestSeat(Deck: ["Wastes", "Wastes"]));
        var land = (Land)game.Place(game.Alice, name, ZoneType.Hand);

        (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(land))).Should().BeTrue();
        await game.ResolveAsync();

        land.Zone.Should().Be(ZoneType.Battlefield);
        land.IsTapped.Should().BeTrue();
    }

    [Theory]
    [Validates("Consider", 2)]
    [Validates("Curate", 2)]
    [Validates("Opt", 2)]
    [Validates("Thought Scour", 2)]
    [InlineData("Consider", "U")]
    [InlineData("Curate", "1U")]
    [InlineData("Opt", "U")]
    [InlineData("Thought Scour", "U")]
    public async Task ACantrip_DrawsOneCard_AfterItsAction(string name, string mana)
    {
        using var game = new TestGame(
            new TestSeat(Deck: ["Mountain", "Island", "Swamp", "Forest", "Plains"]),
            new TestSeat(Deck: ["Wastes", "Wastes", "Wastes"]));
        var top = game.Alice.Zones.Library.GetCards().Take(3).ToList();
        // The action moves the top card away (Thought Scour: two of Alice's own),
        // so the draw takes the next one.
        if (name == "Opt") game.Script(game.Alice).QueueScryDecision(new ScryAction.ScryDecision([top[0]], []));
        if (name == "Consider") game.Script(game.Alice).QueueSurveilDecision(new SurveilAction.SurveilDecision([top[0]], []));
        if (name == "Curate") game.Script(game.Alice).QueueSurveilDecision(new SurveilAction.SurveilDecision([top[0], top[1]], []));
        var card = game.Place(game.Alice, name, ZoneType.Hand);
        game.AddMana(game.Alice, mana);

        object[] targets = name == "Thought Scour" ? [game.Alice] : [];
        (await game.CastAsync(game.Alice, card, targets)).Should().BeTrue();
        await game.ResolveAsync();

        var next = name is "Opt" or "Consider" ? top[1] : top[2];
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Should().BeSameAs(next);
        game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
    }

    [Fact]
    [Validates("Hard Evidence", 1)]
    public async Task HardEvidence_CreatesOneBlueZeroThreeCrab()
    {
        using var game = new TestGame();
        var card = game.Place(game.Alice, "Hard Evidence", ZoneType.Hand);
        game.AddMana(game.Alice, "U");

        (await game.CastAsync(game.Alice, card)).Should().BeTrue();
        await game.ResolveAsync();

        var crab = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Should().ContainSingle().Which;
        crab.IsToken.Should().BeTrue();
        crab.Name.Should().Be("Crab");
        (crab.GetPower(), crab.GetToughness()).Should().Be((0, 3));
        crab.Subtypes.Should().Equal(CardSubtype.Crab);
        Majik.Core.Cards.CardColors.GetColors(crab).Should().Equal(Majik.Core.ValueObjects.ManaColor.Blue);
        game.Alice.Zones.Battlefield.GetCards().OfType<Artifact>().Should().ContainSingle(a => a.Name == "Clue");
    }
}
