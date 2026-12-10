using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Tests.Helpers;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4705 — "Destroy (or exile) target X. Its controller / that player (may)
/// search their library for …" in real games (CR 701.8, 701.23, 701.24). The
/// search belongs to the target's controller whatever the target's type, and
/// follows the removal even when the permanent is not destroyed (CR 608.2c).
/// <see cref="EveryPlayableCardWithTheRider_IsProvedHere"/> keeps the list of
/// cards complete, and each listed card must shuffle with the reason
/// <see cref="LandSearchRider"/> gives, so a card with a search of its own fails.
/// </summary>
[Trait("Category", "Guard")]
public sealed class RemovedPermanentSearchTests
{
    private const string Boseiju = "Boseiju, Who Endures";

    private enum Use { Channel, Ability, Spell, Enters }

    private enum Finds { BasicLand, BasicLandType }

    private sealed record Rider(
        Use Use, string Mana, Finds Finds, bool Tapped, bool May, string[] Targets);

    /// <summary>Every playable card with the rider, and the targets each is proved against.
    /// Darksteel Citadel is an indestructible artifact land; Darksteel Myr an indestructible creature.</summary>
    private static readonly Dictionary<string, Rider> Cards = new()
    {
        [Boseiju] = new(Use.Channel, "1G", Finds.BasicLandType, Tapped: false, May: true,
            ["Mind Stone", "Intangible Virtue", "Underground Mortuary", "Darksteel Citadel"]),
        ["Ghost Quarter"] = new(Use.Ability, "", Finds.BasicLand, Tapped: false, May: true,
            ["Underground Mortuary", "Wastes", "Darksteel Citadel"]),
        ["Demolition Field"] = new(Use.Ability, "2", Finds.BasicLand, Tapped: false, May: true,
            ["Underground Mortuary", "Darksteel Citadel"]),
        ["Volatile Fault"] = new(Use.Ability, "1", Finds.BasicLand, Tapped: false, May: true,
            ["Underground Mortuary", "Darksteel Citadel"]),
        ["Assassin's Trophy"] = new(Use.Spell, "BG", Finds.BasicLand, Tapped: false, May: true,
            ["Mind Stone", "Grizzly Bears", "Underground Mortuary", "Darksteel Citadel"]),
        ["Path to Exile"] = new(Use.Spell, "W", Finds.BasicLand, Tapped: true, May: true,
            ["Grizzly Bears", "Darksteel Myr"]),
        ["Cleansing Wildfire"] = new(Use.Spell, "1R", Finds.BasicLand, Tapped: true, May: true,
            ["Underground Mortuary", "Darksteel Citadel"]),
        ["Sundering Eruption"] = new(Use.Spell, "2R", Finds.BasicLand, Tapped: true, May: true,
            ["Underground Mortuary", "Darksteel Citadel"]),
        ["Magmatic Hellkite"] = new(Use.Enters, "", Finds.BasicLand, Tapped: true, May: false,
            ["Underground Mortuary", "Darksteel Citadel"]),
    };

    public static TheoryData<string, string> CardsAndTargets()
    {
        var data = new TheoryData<string, string>();
        foreach (var (card, rider) in Cards)
            foreach (var target in rider.Targets) data.Add(card, target);
        return data;
    }

    public static TheoryData<string> MayCards() => new(Cards.Where(c => c.Value.May).Select(c => c.Key));

    private static readonly Regex RiderText = new(
        @"\b(?:destroy|exile)\b[^\n]*?\.[^\n]*?\b(?:its controller|that player|that land's controller)\s+(?:may\s+)?search(?:es)?\s+their\s+library",
        RegexOptions.IgnoreCase);

    [Fact]
    public void EveryPlayableCardWithTheRider_IsProvedHere()
    {
        using var game = new TestGame();
        // A double-faced card's text is on its faces; it is built by its front face's name.
        var playable = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, int.MaxValue)
            .Where(e => e.Faces.Select(f => f.OracleText).Prepend(e.OracleText).Any(t => RiderText.IsMatch(t ?? "")))
            .Select(e => e.Name.Split(" // ")[0])
            .Distinct(StringComparer.Ordinal)
            .Where(name => CardImplementation.IsPlayable(game.Game.CreateCard(game.Alice, name), out _))
            .Order(StringComparer.Ordinal)
            .ToList();

        playable.Should().BeEquivalentTo(Cards.Keys.Append("Settle the Wreckage"),
            "each playable card with the rider is proved in a game here (Settle the Wreckage: the player is "
            + "its target, not a removed permanent's controller; SettleTheWreckageTests)");
    }

    [Theory]
    [MemberData(nameof(CardsAndTargets))]
    public async Task TheTargetsController_Searches_AndTheLandEnters(string cardName, string targetName)
    {
        var rider = Cards[cardName];
        using var game = new TestGame(alice: new(Deck: ["Island"]),
            bob: new(Deck: ["Llanowar Elves", "Stomping Ground", "Swamp"]));
        var searcher = Seat(game, game.Bob, accept: true);
        searcher.PaysLife = true; // a found Stomping Ground enters untapped
        var target = game.Place(game.Bob, targetName);
        var shuffles = game.Record<LibraryShuffledEvent>();

        await UseOn(game, cardName, rider, target);

        shuffles.Should().ContainSingle().Which.Reason.Should().Be($"search:{cardName}",
            "the search is LandSearchRider's, not one of the card's own");

        var indestructible = targetName.StartsWith("Darksteel", StringComparison.Ordinal);
        target.Zone.Should().Be(
            cardName == "Path to Exile" ? ZoneType.Exile
            : indestructible ? ZoneType.Battlefield : ZoneType.Graveyard);
        searcher.Asked.Should().Be(rider.May ? 1 : 0, "CR 603.5: a \"may\" is the searcher's choice");
        searcher.Offered.Should().ContainSingle().Which.Should().BeEquivalentTo(
            rider.Finds == Finds.BasicLandType ? ["Stomping Ground", "Swamp"] : new[] { "Swamp" });
        var fetched = (Permanent)game.Bob.Zones.Battlefield.GetCards()
            .Single(c => c.Name is "Stomping Ground" or "Swamp");
        fetched.IsTapped.Should().Be(rider.Tapped);
    }

    [Theory]
    [MemberData(nameof(MayCards))]
    public async Task TheTargetsController_MayDecline_AndTheLibraryIsNotShuffled(string cardName)
    {
        var rider = Cards[cardName];
        using var game = new TestGame(alice: new(Deck: ["Island"]), bob: new(Deck: ["Swamp", "Mountain"]));
        var searcher = Seat(game, game.Bob, accept: false);
        var target = game.Place(game.Bob, rider.Targets[0]);
        var shuffles = game.Record<LibraryShuffledEvent>();

        await UseOn(game, cardName, rider, target);

        searcher.Asked.Should().Be(1);
        searcher.Offered.Should().BeEmpty();
        shuffles.Should().BeEmpty("CR 701.24: no search, no shuffle");
        game.Bob.Zones.Library.GetCards().Select(c => c.Name).Should().Equal("Swamp", "Mountain");
    }

    [Theory]
    [InlineData(Boseiju)]
    [InlineData("Magmatic Hellkite")]
    public async Task ASearcherMayFindNothing_AndStillShuffles(string cardName)
    {
        var rider = Cards[cardName];
        using var game = new TestGame(bob: new(Deck: ["Swamp"]));
        var searcher = Seat(game, game.Bob, accept: true);
        searcher.FindsNothing = true;
        var shuffles = game.Record<LibraryShuffledEvent>();

        await UseOn(game, cardName, rider, game.Place(game.Bob, rider.Targets[0]));

        searcher.Offered.Should().ContainSingle().Which.Should().Equal("Swamp");
        shuffles.Should().ContainSingle("CR 701.23b: the library was searched, so it is shuffled");
        game.Bob.Zones.Library.GetCards().Select(c => c.Name).Should().Equal("Swamp");
    }

    [Fact]
    public async Task TheController_NotTheOwner_Searches()
    {
        using var game = new TestGame(alice: new(Deck: ["Island"]), bob: new(Deck: ["Swamp"]));
        var searcher = Seat(game, game.Bob, accept: true);
        // Alice's land under Bob's control: it stays in Alice's battlefield list.
        var stolen = game.Place(game.Alice, "Underground Mortuary");
        stolen.ChangeController(game.Bob);

        await UseOn(game, "Ghost Quarter", Cards["Ghost Quarter"], stolen);

        game.Alice.Zones.Graveyard.GetCards().Should().Contain(stolen);
        searcher.Asked.Should().Be(1, "CR 608.2h: \"its controller\" as it was destroyed, not its owner");
        game.Bob.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Equal("Swamp");
    }

    [Fact]
    public async Task VolatileFault_ThenCreatesATreasure()
    {
        using var game = new TestGame(bob: new(Deck: ["Swamp"]));
        Seat(game, game.Bob, accept: true);

        await UseOn(game, "Volatile Fault", Cards["Volatile Fault"], game.Place(game.Bob, "Underground Mortuary"));

        game.Alice.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Equal("Treasure");
    }

    [Fact]
    public async Task DemolitionField_ItsControllerSearchesToo()
    {
        using var game = new TestGame(alice: new(Deck: ["Island"]), bob: new(Deck: ["Swamp"]));
        var bob = Seat(game, game.Bob, accept: true);
        var alice = Seat(game, game.Alice, accept: true);
        var field = game.Place(game.Alice, "Demolition Field");
        alice.Target = game.Place(game.Bob, "Underground Mortuary");
        game.AddMana(game.Alice, "2");

        (await game.ActivateAsync(game.Alice, TargetedAbility(field))).Should().BeTrue();
        await game.ResolveAsync();

        bob.Asked.Should().Be(1);
        alice.Asked.Should().Be(1);
        game.Alice.Zones.Battlefield.GetCards().Select(c => c.Name).Should().Equal("Island");
    }

    [Theory]
    [InlineData(true, 18, false)]
    [InlineData(false, 20, true)]
    public async Task Boseiju_FindsAShockLand_AndItsControllerChoosesHowItEnters(bool payLife, int life, bool tapped)
    {
        using var game = new TestGame(bob: new(Deck: ["Stomping Ground"]));
        var searcher = Seat(game, game.Bob, accept: true);
        searcher.PaysLife = payLife;
        var target = game.Place(game.Bob, "Mind Stone");

        await UseOn(game, Boseiju, Cards[Boseiju], target);

        var ground = (Permanent)game.Bob.Zones.Battlefield.GetCards().Single(c => c.Name == "Stomping Ground");
        ground.IsTapped.Should().Be(tapped);
        game.Bob.LifeTotal.Should().Be(life);
    }

    [Theory]
    [InlineData(Boseiju)]
    [InlineData("Demolition Field")]
    [InlineData("Ghost Quarter")]
    public async Task ATargetGoneBeforeResolution_NobodySearches(string cardName)
    {
        var rider = Cards[cardName];
        using var game = new TestGame(alice: new(Deck: ["Island"]), bob: new(Deck: ["Swamp"]));
        var alice = Seat(game, game.Alice, accept: true);
        var bob = Seat(game, game.Bob, accept: true);
        var target = game.Place(game.Bob, "Underground Mortuary");
        var card = game.Place(game.Alice, cardName, rider.Use == Use.Channel ? ZoneType.Hand : ZoneType.Battlefield);
        game.AddMana(game.Alice, rider.Mana);
        alice.Target = target;
        (await game.ActivateAsync(game.Alice, TargetedAbility(card))).Should().BeTrue();
        using (game.Game.EnterScope())
        {
            game.Services.Zones.MoveCard(target, ZoneType.Battlefield, ZoneType.Hand, game.Bob);
        }

        await game.ResolveAsync();

        (alice.Asked + bob.Asked).Should().Be(0, "CR 608.2b: the ability's only target is illegal");
        alice.Offered.Concat(bob.Offered).Should().BeEmpty();
    }

    private static ActivatedAbility TargetedAbility(ICard card) =>
        card.Abilities.OfType<ActivatedAbility>().Single(a => a.TargetRequests.Count > 0);

    private static async Task UseOn(TestGame game, string cardName, Rider rider, ICard target)
    {
        var alice = Seat(game, game.Alice, accept: false);
        alice.Target = target;
        if (rider.Use == Use.Enters)
        {
            game.Enter(game.Alice, cardName);
        }
        else
        {
            var card = game.Place(game.Alice, cardName,
                rider.Use == Use.Ability ? ZoneType.Battlefield : ZoneType.Hand);
            if (rider.Mana.Length > 0) game.AddMana(game.Alice, rider.Mana);
            // Demolition Field: Alice declines her own "you may search".
            var ok = rider.Use == Use.Spell
                ? await game.CastAsync(game.Alice, card)
                : await game.ActivateAsync(game.Alice, TargetedAbility(card));
            ok.Should().BeTrue();
            if (rider.Use == Use.Ability)
                card.Zone.Should().Be(ZoneType.Graveyard, "CR 602.2b: the sacrifice is a cost, paid before it resolves");
        }

        await game.ResolveAsync();
    }

    private static Searcher Seat(TestGame game, Player player, bool accept)
    {
        var agent = new Searcher(accept);
        game.SetAgent(player, agent);
        return agent;
    }

    /// <summary>A seat that records the searches it is asked about and offered.</summary>
    private sealed class Searcher(bool accept) : DelegatingAgent, IPlayerAgent
    {
        public int Asked { get; private set; }
        public List<string[]> Offered { get; } = [];
        public bool PaysLife { get; set; }
        public ICard? Target { get; set; }
        public bool FindsNothing { get; set; }

        public override Task<IReadOnlyList<object>> ChooseTargetsAsync(
            GameContext ctx, TargetRequest request, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<object>>([Target!]);

        public Task<bool> ChooseOptionalAsync(
            string question, BotIntent intent, string? sourceCardName, CancellationToken ct = default)
        {
            question.Should().StartWith("Search your library");
            Asked++;
            return Task.FromResult(accept);
        }

        public Task<ICard?> ChooseLibraryPickAsync(
            GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, bool optional, CancellationToken ct = default)
        {
            Offered.Add(candidates.Select(c => c.Name).ToArray());
            return Task.FromResult(FindsNothing || candidates.Count == 0 ? null : candidates[0]);
        }

        public Task<bool> ChooseYesNoAsync(
            GameContext? ctx, string question, string? sourceCardName, CancellationToken ct = default) =>
            Task.FromResult(PaysLife);

        // Sundering Eruption asks which face to cast (CR 712.11b): the first, the front.
        public override Task<IReadOnlyList<object>> ChooseAsync(
            GameContext ctx, ChoiceRequest req, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<object>>([req.Candidates[0]]);
    }
}
