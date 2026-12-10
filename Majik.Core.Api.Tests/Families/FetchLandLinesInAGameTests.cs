using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of printed lines that are wholly "{T}, Pay
/// 1 life, Sacrifice this land: Search your library for a [basic land type]
/// or [basic land type] card, put it onto the battlefield, then shuffle."
/// (the fetch lands). Every card with a definition that prints the line is
/// played in a real game: the cost is paid as the ability is activated (CR
/// 602.2b) and the ability waits on the stack (it adds no mana, CR 605.1a);
/// as it resolves a card of either land type enters under the searcher's
/// control, a basic land or not (the line asks for the land type, CR 305.6),
/// never a land of another type, and the library is shuffled whether or not
/// a card was found (CR 701.19). The citation is
/// <c>family:fetch-land(Island or Swamp)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class FetchLandLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("fetch-land", (_, text) => Read(text), NotYet);

    private static readonly string[] LandTypes = ["Plains", "Island", "Swamp", "Mountain", "Forest"];

    private static readonly Regex Shape = new(
        @"^\{T\}, Pay 1 life, Sacrifice this land: Search your library for an? (Plains|Island|Swamp|Mountain|Forest) or (Plains|Island|Swamp|Mountain|Forest) card, put it onto the battlefield, then shuffle\.$",
        RegexOptions.CultureInvariant);

    /// <summary>"Island or Swamp" for the line; null for any other line.</summary>
    public static string? Read(string text) =>
        Shape.Match(text) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            ? $"{m.Groups[1].Value} or {m.Groups[2].Value}"
            : null;

    /// <summary>A land that is not basic and has the basic land type (a shock land).</summary>
    private static readonly Dictionary<string, string> NonbasicWith = new()
    {
        ["Plains"] = "Temple Garden", ["Island"] = "Watery Grave", ["Swamp"] = "Watery Grave",
        ["Mountain"] = "Stomping Ground", ["Forest"] = "Temple Garden",
    };

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryFetchLandLine_PaysItsCost_AndFetchesALandOfEitherTypeOnly(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var types = line.Parameters.Split(" or ");
        var others = LandTypes.Where(t => !types.Contains(t)).ToArray();

        // Every card of either type is offered, basic or not (CR 305.6), and no
        // other; the one its controller chooses enters, not the first one found.
        var nonbasicOfTheFirst = NonbasicWith[types[0]];
        var chosen = await Fetched(name, [others[0], types[0], "Wastes", nonbasicOfTheFirst, types[1], others[1], "Darksteel Citadel", others[2]], pick: types[1]);
        chosen.Offered.Should().BeEquivalentTo([types[0], nonbasicOfTheFirst, types[1]],
            $"the {types[0]} and {types[1]} cards of the library, {nonbasicOfTheFirst} among them, and no other land");
        chosen.Entered.Should().Be(types[1]);

        foreach (var type in types)
        {
            (await Fetched(name, [others[0], "Wastes", others[1], type, others[2]])).Entered
                .Should().Be(type, $"{name} finds the {type}: the only {types[0]} or {types[1]} card of the library");
            var nonbasic = NonbasicWith[type];
            (await Fetched(name, [others[0], nonbasic, "Wastes"], pick: nonbasic)).Entered
                .Should().Be(nonbasic, $"{nonbasic} is a {type} card without being basic");
        }

        // CR 701.19b — its controller may find nothing; the cost stays paid and the library is shuffled.
        var declined = await Fetched(name, [types[0], types[1], others[0]], decline: true);
        declined.Offered.Should().HaveCount(2);
        declined.Entered.Should().BeNull("its controller chose to find nothing");

        var none = await Fetched(name, [others[0], "Wastes", others[1], others[2], "Darksteel Citadel"]);
        none.Offered.Should().BeEmpty($"no card of the library is a {types[0]} or a {types[1]}");
        none.Entered.Should().BeNull("nothing is found, and the cost stays paid");
    }

    /// <summary>The fetch land is activated with <paramref name="library"/>
    /// as its controller's library; the name of the land that entered, or
    /// null when none did, and the cards the search offered.</summary>
    private static async Task<(string? Entered, IReadOnlyList<string> Offered)> Fetched(
        string name, string[] library, string? pick = null, bool decline = false)
    {
        using var game = new TestGame(alice: new(Deck: library), bob: new(Deck: ["Wastes", "Wastes"]));
        var land = (Permanent)game.Place(game.Alice, name);
        var paid = game.Record<LifePaidEvent>();
        var shuffled = game.Record<LibraryShuffledEvent>();
        var damage = game.Record<DamageDealtEvent>();
        var ability = land.Abilities.OfType<IActivatedAbility>().Should()
            .ContainSingle(a => !(a is IManaAbility), $"{name} has the one activated ability, and it adds no mana").Subject;
        // A shock land that is found asks its own question as it enters: not paid, it enters tapped.
        var script = game.Script(game.Alice);
        script.QueueYesNo(false);
        if (decline) script.QueueLibraryPick(_ => null);
        else if (pick is not null) script.QueueLibraryPick(offered => offered.First(c => c.Name == pick));

        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue($"{name} is untapped and its controller has life to pay");

        // CR 602.2b — the whole cost is paid as the ability is activated.
        land.Zone.Should().Be(ZoneType.Graveyard, "it is sacrificed as a cost");
        game.Alice.LifeTotal.Should().Be(19, "1 life is paid as a cost (CR 119.4)");
        paid.Should().ContainSingle().Which.Amount.Should().Be(1);
        damage.Should().BeEmpty("paying life is not damage");
        // CR 605.1a — it adds no mana, so it uses the stack and can be responded to.
        game.Services.Stack.GetAll().Should().ContainSingle("the ability waits on the stack");
        game.Alice.Zones.Library.GetCards().Should().HaveCount(library.Length, "nothing is searched for until it resolves");
        shuffled.Should().BeEmpty();

        await game.ResolveAsync();

        var entered = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().ToList();
        entered.Count.Should().BeLessThanOrEqualTo(1, "one card is put onto the battlefield");
        shuffled.Should().Contain(s => s.Player == game.Alice, "\"then shuffle\", whether or not a card was found (CR 701.19)");
        game.Alice.Zones.Library.GetCards().Should().HaveCount(library.Length - entered.Count);
        game.Alice.Zones.Hand.GetCards().Should().BeEmpty("the card is put onto the battlefield, not into the hand");
        game.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
        game.Bob.Zones.Library.GetCards().Should().HaveCount(2);
        (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((19, 20));
        land.Zone.Should().Be(ZoneType.Graveyard);
        var offered = script.LibraryPicksSeen.Should().ContainSingle("one search").Subject.Candidates.Select(c => c.Name).ToList();
        if (entered.Count == 0) return (null, offered);

        var found = entered[0];
        found.Controller.Should().Be(game.Alice, "it enters under the searcher's control");
        found.Owner.Should().Be(game.Alice);
        if (library.Contains(found.Name) && LandTypes.Contains(found.Name))
            found.IsTapped.Should().BeFalse("\"put it onto the battlefield\": a basic land enters untapped");
        return (found.Name, offered);
    }
}
