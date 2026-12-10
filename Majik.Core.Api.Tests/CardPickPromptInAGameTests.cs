using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5199: the prompt for a card pick says whether none may be taken, from the
/// decision record (CR 608.2d, 609.3). A client offers "none" at a minimum of
/// 0 and not at a minimum of 1. Real games, answered with wire commands.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>Every card choice shown, as its minimum and maximum. Where
    /// <paramref name="tryNone"/>, "none" is sent first and
    /// <c>NoneRefused</c> says whether the engine refused it.</summary>
    private static List<(int Min, int Max, bool NoneRefused)> CardPicks(Table t, bool tryNone = false)
    {
        var seen = new List<(int, int, bool)>();
        t.Observe = p =>
        {
            if (p.ChoiceView is not { Kind: "PickOne" } view || p.Candidates is not { Count: > 0 }) return;
            GameCommand none = p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand))
                ? new ChooseLibraryPickCommand(null)
                : new ChoiceCommand(view.Kind, Array.Empty<Guid>());
            var refused = tryNone && t.Facade.SubmitAsync(none with { PlayerId = p.PlayerId }).IsFaulted;
            lock (seen) seen.Add((view.Min, view.Max, refused));
        };
        return seen;
    }

    // "Draw two cards, then discard two cards."
    [Fact]
    public async Task FaithlessLooting_APickFromAHandThatMustBeMade_OffersNoNone()
    {
        var alice = new Seat
        {
            Hand = ["Faithless Looting", "Lightning Bolt", "Shock"], Lands = [CardSubtype.Mountain],
            Picks = ["Lightning Bolt", "Shock"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var picks = CardPicks(t, tryNone: true);

        await Play(t, alice, bob, 1, 0, new Step(true, "Faithless Looting", () => InMain(t)));

        picks.Should().Equal((1, 1, true), (1, 1, true));
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull();
    }

    [Fact]
    public async Task ArborealGrazer_AMayPickFromAHand_OffersNone()
    {
        var alice = new Seat
        {
            Hand = ["Arboreal Grazer", "Mountain"], Lands = [CardSubtype.Forest], DeclineChoices = true,
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var picks = CardPicks(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Arboreal Grazer", () => InMain(t)));

        picks.Should().Equal((0, 1, false));
        t.Find(t.Alice, "Mountain", ZoneType.Hand).Should().NotBeNull("declined");
    }

    // "When this land enters, return a land you control to its owner's hand."
    [Fact]
    public async Task SimicGrowthChamber_APickFromTheBattlefieldThatMustBeMade_OffersNoNone()
    {
        var alice = new Seat { Hand = ["Simic Growth Chamber"], Lands = [CardSubtype.Swamp], Picks = ["Swamp"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var picks = CardPicks(t, tryNone: true);

        await Play(t, alice, bob, 1, 0, new Step(true, "Simic Growth Chamber", () => InMain(t)) { PlayLand = true });

        picks.Should().Equal((1, 1, true));
        t.Find(t.Alice, "Swamp", ZoneType.Hand).Should().NotBeNull();
    }

    [Fact]
    public async Task GrappleWithThePast_AMayPickFromAGraveyard_OffersNone()
    {
        var alice = new Seat
        {
            Hand = ["Grapple with the Past"], Graveyard = ["Grizzly Bears"], Lands = Lands(CardSubtype.Forest, 2),
            DeclineChoices = true,
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var picks = CardPicks(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Grapple with the Past", () => InMain(t)));

        picks.Should().Equal((0, 1, false));
        t.Find(t.Alice, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull("declined");
    }

    // "Look at the top two cards of your library. Put one of them into your
    // hand and the other on the bottom of your library."
    [Fact]
    public async Task SeaGateOracle_ALibraryPickThatMustBeMade_OffersNoNone()
    {
        var alice = new Seat
        {
            Hand = ["Sea Gate Oracle"], LibraryTop = ["Lightning Bolt"], Lands = Lands(CardSubtype.Island, 3),
            Picks = ["Lightning Bolt"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var picks = CardPicks(t, tryNone: true);

        await Play(t, alice, bob, 1, 0, new Step(true, "Sea Gate Oracle", () => InMain(t)));

        picks.Should().Equal((1, 1, true));
        t.Find(t.Alice, "Lightning Bolt", ZoneType.Hand).Should().NotBeNull();
    }

    // CR 701.23b: a search for a card with a stated quality may find nothing.
    [Fact]
    public async Task SylvanScrying_AMayPickFromALibrarySearch_OffersNone()
    {
        var alice = new Seat
        {
            Hand = ["Sylvan Scrying"], Library = ["Mountain"], Lands = Lands(CardSubtype.Forest, 2),
            DeclineSearch = true,
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var picks = CardPicks(t);

        await Play(t, alice, bob, 1, 0, new Step(true, "Sylvan Scrying", () => InMain(t)));

        picks.Should().Equal((0, 1, false));
        t.Find(t.Alice, "Mountain", ZoneType.Library).Should().NotBeNull("found nothing");
    }
}
