using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4999 — the family of printed lines that are wholly "{T}, Sacrifice this
/// land: Search your library for a basic land card, put it onto the
/// battlefield tapped, then shuffle.", with or without a mana cost before
/// {T} (Evolving Wilds, Terramorphic Expanse; Promising Vein with {1}).
/// Every card with a definition that prints the line is played in a real
/// game: the cost is paid as the ability is activated (CR 602.2b) and the
/// ability waits on the stack (it adds no mana, CR 605.1a); as it resolves
/// every basic land card of the library is offered (a Wastes and a snow
/// basic land are basic, CR 205.4a) and no land that only has a basic land
/// type (CR 305.6); the chosen one enters tapped under the searcher's
/// control; its controller may find nothing (CR 701.19b); and the library is
/// shuffled whether or not a card was found (CR 701.19). Activation by a
/// controller who does not own the land is not covered: every activated and
/// mana ability of the engine still keeps the owner (#5026). The citation is
/// <c>family:sacrifice-for-a-basic-land(0;tapped)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class BasicLandSearchLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("sacrifice-for-a-basic-land", (_, text) => Read(text), NotYet);

    private static readonly Regex Shape = new(
        @"^(?:\{([1-9])\}, )?\{T\}, Sacrifice this land: Search your library for a basic land card, put it onto the battlefield tapped, then shuffle\.$",
        RegexOptions.CultureInvariant);

    /// <summary>"0;tapped" for the line, "1;tapped" with {1} before {T}; null for any other line.</summary>
    public static string? Read(string text) =>
        Shape.Match(text) is { Success: true } m ? (m.Groups[1].Success ? m.Groups[1].Value : "0") + ";tapped" : null;

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryBasicLandSearchLine_PaysItsCost_AndPutsAChosenBasicLandOntoTheBattlefieldTapped(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var mana = line.Parameters.Split(';')[0];

        // Every basic land card is offered and no other; the one its controller chooses enters, not the first found.
        string[] library = ["Temple Garden", "Forest", "Darksteel Citadel", "Wastes", "Grizzly Bears", "Snow-Covered Island", "Watery Grave", "Swamp", "Dryad Arbor"];
        string[] basics = ["Forest", "Wastes", "Snow-Covered Island", "Swamp"];
        foreach (var pick in basics)
        {
            var chosen = await Searched(name, mana, library, pick: pick);
            chosen.Offered.Should().BeEquivalentTo(basics,
                "the basic land cards of the library (CR 205.4a), and no land that only has a basic land type (CR 305.6)");
            chosen.Entered.Should().Be(pick);
        }

        // CR 701.19b — its controller may find nothing; the cost stays paid and the library is shuffled.
        var declined = await Searched(name, mana, library, decline: true);
        declined.Offered.Should().BeEquivalentTo(basics);
        declined.Entered.Should().BeNull("its controller chose to find nothing");

        var none = await Searched(name, mana, ["Temple Garden", "Darksteel Citadel", "Grizzly Bears", "Watery Grave"]);
        none.Offered.Should().BeEmpty("no card of the library is a basic land");
        none.Entered.Should().BeNull("nothing is found, and the cost stays paid");

        // Tapped, or without the mana of its cost, it cannot be activated (CR 602.2b, 107.5).
        using (var game = new TestGame(alice: new(Deck: ["Forest"])))
        {
            var land = (Permanent)game.Place(game.Alice, name);
            var ability = Search(land);
            if (mana != "0")
            {
                (await game.ActivateAsync(game.Alice, ability)).Should().BeFalse($"{name} costs {{{mana}}}");
                land.Zone.Should().Be(ZoneType.Battlefield, "an activation that is not paid for is reversed (CR 732.1)");
                land.IsTapped.Should().BeFalse();
            }
            using (game.Game.EnterScope()) Majik.Core.Primitives.Fx.Tap(land, game.Alice);
            game.AddMana(game.Alice, "5");
            (await game.ActivateAsync(game.Alice, ability)).Should().BeFalse($"{name} is tapped");
            land.Zone.Should().Be(ZoneType.Battlefield);
            game.Alice.Zones.Library.GetCards().Should().HaveCount(1);
            game.Services.Stack.GetAll().Should().BeEmpty();
        }
    }

    private static IActivatedAbility Search(ICard land) =>
        // A card's other activated ability, if it has one, targets (Escape Tunnel); the search does not.
        land.Abilities.OfType<ActivatedAbility>().Where(a => a is not IManaAbility && a.TargetRequests.Count == 0)
            .Should().ContainSingle($"{land.Name} has the one ability that searches for a basic land").Subject;

    /// <summary>The land is activated with <paramref name="library"/> as its
    /// controller's library; the name of the land that entered, or null when
    /// none did, and the cards the search offered.</summary>
    private static async Task<(string? Entered, IReadOnlyList<string> Offered)> Searched(
        string name, string mana, string[] library, string? pick = null, bool decline = false)
    {
        using var game = new TestGame(alice: new(Deck: library), bob: new(Deck: ["Forest", "Forest"]));
        var land = (Permanent)game.Place(game.Alice, name);
        var shuffled = game.Record<LibraryShuffledEvent>();
        var script = game.Script(game.Alice);
        if (decline) script.QueueLibraryPick(_ => null);
        else if (pick is not null) script.QueueLibraryPick(offered => offered.First(c => c.Name == pick));
        if (mana != "0") game.AddMana(game.Alice, mana);
        game.AddMana(game.Alice, "C");

        (await game.ActivateAsync(game.Alice, Search(land))).Should().BeTrue($"{name} is untapped and its cost can be paid");

        // CR 602.2b — the whole cost is paid as the ability is activated.
        land.Zone.Should().Be(ZoneType.Graveyard, "it is sacrificed as a cost");
        game.Alice.ManaPool.Counts.Should().Be(ManaCounts.Of(ManaCost.Parse("C")), $"{name} costs {(mana == "0" ? "no mana" : "{" + mana + "}")}");
        // CR 605.1a — it adds no mana, so it uses the stack and can be responded to.
        game.Services.Stack.GetAll().Should().ContainSingle("the ability waits on the stack");
        game.Alice.Zones.Library.GetCards().Should().HaveCount(library.Length, "nothing is searched for until it resolves");
        shuffled.Should().BeEmpty();

        await game.ResolveAsync();

        var entered = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().ToList();
        entered.Count.Should().BeLessThanOrEqualTo(1, "one card is put onto the battlefield");
        shuffled.Should().Contain(s => s.Player == game.Alice, "\"then shuffle\", whether or not a card was found (CR 701.19)");
        shuffled.Should().NotContain(s => s.Player == game.Bob);
        game.Alice.Zones.Library.GetCards().Should().HaveCount(library.Length - entered.Count);
        game.Alice.Zones.Hand.GetCards().Should().BeEmpty("the card is put onto the battlefield, not into the hand");
        game.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
        game.Bob.Zones.Library.GetCards().Should().HaveCount(2);
        (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20), "the line costs no life");
        land.Zone.Should().Be(ZoneType.Graveyard);
        var offered = script.LibraryPicksSeen.Should().ContainSingle("one search").Subject.Candidates.Select(c => c.Name).ToList();
        if (entered.Count == 0) return (null, offered);

        var found = entered[0];
        found.Controller.Should().Be(game.Alice, "it enters under the searcher's control");
        found.Owner.Should().Be(game.Alice);
        found.IsTapped.Should().BeTrue("\"put it onto the battlefield tapped\"");
        return (found.Name, offered);
    }
}
