using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.TestSupport;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5298 — every draw goes through the one draw primitive (<c>Fx.DrawCards</c> /
/// <c>Fx.DrawCardsAsync</c>), so the draw replacements apply to a spell's draw
/// like any other (CR 121.1, 614.1a): dredge (CR 702.52a), Laboratory Maniac's
/// win on an empty library, Spirit of the Labyrinth's limit of one draw a turn.
/// Real games through <see cref="GameFacade"/>, cards built by the deck path.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class DrawPrimitiveInAGameTests
{
    private static bool OffersDredge(LiveTable t) =>
        t.Prompts.Any(p => p.YesNoView?.Question.StartsWith("Dredge", StringComparison.Ordinal) == true);

    /// <summary>The draw step's draw of a seat that is not Alice or Bob: Carol's
    /// dredge is offered to her and taken (CR 504.1, 702.52a), at three seats.</summary>
    [Fact]
    public async Task AtThreeSeats_TheThirdPlayersDrawStepDraw_CanBeDredged()
    {
        var t = LiveTable.Create(new Seat(), new Seat(), new Seat(Graveyard: ["Stinkweed Imp"]));
        var imp = t.In(t.Carol, ZoneType.Graveyard, "Stinkweed Imp");
        var library = t.Carol.Zones.Library.Count;

        await t.RunAsync(_ => null, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        OffersDredge(t).Should().BeTrue("the draw step's draw is replaced by dredge, so the player is asked");
        imp.Zone.Should().Be(ZoneType.Hand, "Carol dredged 5 instead of drawing (CR 702.52a)");
        t.Carol.Zones.Library.Count.Should().Be(library - 5);
    }

    [Fact]
    public async Task Brainstorm_WithStinkweedImpInTheGraveyard_OffersDredgeForTheFirstCard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brainstorm"], Battlefield: ["Island"], Graveyard: ["Stinkweed Imp"]), new Seat());
        var brainstorm = t.In(t.Alice, ZoneType.Hand, "Brainstorm");
        var imp = t.In(t.Alice, ZoneType.Graveyard, "Stinkweed Imp");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(brainstorm)));

        t.Problems.Should().BeEmpty();
        brainstorm.Zone.Should().Be(ZoneType.Graveyard, "it resolved");
        OffersDredge(t).Should().BeTrue("Brainstorm's first draw is replaceable by dredge (CR 614.1a, 702.52a)");
        imp.Zone.Should().NotBe(ZoneType.Graveyard, "dredged back to the hand instead of drawing a card (Brainstorm then put two cards back)");
        t.Alice.Zones.Graveyard.Count.Should().Be(1 + 5, "Brainstorm and the five cards dredge milled");
    }

    [Fact]
    public async Task Brainstorm_WithDredgeDeclined_DrawsThreeCards()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brainstorm"], Battlefield: ["Island"], Graveyard: ["Stinkweed Imp"]), new Seat());
        t.YesNoAnswer = false;
        var brainstorm = t.In(t.Alice, ZoneType.Hand, "Brainstorm");
        var imp = t.In(t.Alice, ZoneType.Graveyard, "Stinkweed Imp");
        var library = t.Alice.Zones.Library.Count;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(brainstorm)));

        t.Problems.Should().BeEmpty();
        OffersDredge(t).Should().BeTrue();
        imp.Zone.Should().Be(ZoneType.Graveyard, "the player declined");
        t.Alice.Zones.Hand.Count.Should().Be(1, "three drawn, two put back");
        t.Alice.Zones.Library.Count.Should().Be(library - 1, "three drawn, two put back on top");
    }

    /// <summary>CR 121.1, 614.1a, 704.5b — with one card left, Brainstorm's
    /// second draw would draw from an empty library: Laboratory Maniac replaces
    /// it, and Alice wins instead of losing.</summary>
    [Fact]
    public async Task LaboratoryManiac_WithOneCardInTheLibrary_ThenBrainstorm_Wins()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Brainstorm"], Battlefield: ["Island", "Laboratory Maniac"], Wastes: 1), new Seat());
        var brainstorm = t.In(t.Alice, ZoneType.Hand, "Brainstorm");
        t.Alice.Zones.Library.Count.Should().Be(1);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(brainstorm)), maxTurns: 2);

        t.Problems.Should().BeEmpty();
        t.Alice.HasLost.Should().BeFalse("the empty-library draw was replaced by a win");
        t.Bob.HasLost.Should().BeTrue("Alice wins the game instead of drawing from an empty library");
    }

    /// <summary>Without the replacement, the same draw from an empty library
    /// loses the game (CR 704.5b): the one primitive sets the flag.</summary>
    [Fact]
    public async Task Brainstorm_OnAnEmptyLibrary_LosesTheGame()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Brainstorm"], Battlefield: ["Island"], Wastes: 1), new Seat());
        var brainstorm = t.In(t.Alice, ZoneType.Hand, "Brainstorm");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(brainstorm)), maxTurns: 2);

        t.Problems.Should().BeEmpty();
        t.Alice.HasLost.Should().BeTrue("Brainstorm tried to draw a second card from an empty library (CR 704.5b)");
    }

    private static async Task<int> BobHandAfterCrypticCommandDraw(bool spirit)
    {
        var t = LiveTable.Create(
            new Seat(),
            new Seat(Hand: ["Cryptic Command"], Battlefield: ["Island", "Island", "Island", "Island"]));
        t.PreferNames.AddRange(["Tap all creatures your opponents control.", "Draw a card."]);
        var cryptic = t.In(t.Bob, ZoneType.Hand, "Cryptic Command");
        var cast = false;
        if (spirit)
        {
            // A game does not build Spirit with its static yet (#4790: it is refused), so
            // the factory-built card, wired to the game's bus and players, enters the
            // battlefield by a real zone move (which registers the restriction).
            var card = SpiritOfTheLabyrinthFactory.Create(t.Alice, () => t.Facade.Seats, t.Facade.EventBus);
            StartingPosition.Put(t.Facade, t.Alice, card, ZoneType.Library);
            t.Facade.Zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield);
        }
        await t.RunAsync(_ => null, p =>
        {
            if (cast || t.Facade.ActivePlayerId != t.Bob.Id || !t.IsMain || t.StackCount > 0) return null;
            cast = true;
            return LiveTable.Cast(cryptic);
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        cryptic.Zone.Should().Be(ZoneType.Graveyard, "it resolved");
        return t.Bob.Zones.Hand.Count;
    }

    /// <summary>Bob draws in his draw step, then Cryptic Command's "draw a card"
    /// is his second draw of the turn: Spirit of the Labyrinth stops it
    /// (CR 614.1a).</summary>
    [Fact]
    public async Task SpiritOfTheLabyrinth_LimitsACrypticCommandDraw()
    {
        (await BobHandAfterCrypticCommandDraw(spirit: false)).Should().Be(2, "draw step card, then Cryptic Command's draw");
        (await BobHandAfterCrypticCommandDraw(spirit: true)).Should().Be(1, "the second draw of the turn was stopped");
    }
}
