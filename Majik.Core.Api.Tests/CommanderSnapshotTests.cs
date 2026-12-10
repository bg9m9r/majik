using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4771 — what a client reads of a Commander game (CR 903) in
/// <see cref="GameStateDto"/>: each player's command zone, which cards are
/// commanders, the commander tax (CR 903.8) and commander damage (CR 903.10a).
/// Every value hangs off the <see cref="GameStateDto.Players"/> entry of the
/// player it belongs to, keyed by ids, the same for two seats and for five.
/// </summary>
public sealed class CommanderSnapshotTests
{
    private static readonly ICardRepository Cards = EmbeddedCardRepository.Shared;

    private static readonly string[] Names =
    [
        "Isamaru, Hound of Konda", "Ragavan, Nimble Pilferer", "Thalia, Guardian of Thraben",
        "Kari Zev, Skyship Raider", "Yawgmoth, Thran Physician",
    ];

    private static readonly string[] Identities = ["White", "Red", "White", "Red", "Black"];

    private static GameFacade Table(int seats) => GameFacade.Create(CommanderGameThroughTheFacadeTests.Table(seats));

    /// <summary>Every view of the game: each seat's, then the spectator's.</summary>
    private static IEnumerable<GameStateDto> Views(GameFacade facade) =>
        facade.Seats.Select(p => facade.GetStateFor(p.Id)!).Append(facade.GetState());

    private static IEnumerable<CardSnapshotDto> EveryCard(GameStateDto state) =>
        state.Players.SelectMany(p => new[] { p.Hand, p.Battlefield, p.Graveyard, p.Library, p.Exile, p.Command! })
            .SelectMany(z => z.Cards);

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void TheSnapshot_ShowsEverySeatsCommandZoneAndCommanders_TheSameToEveryViewer(int seats)
    {
        using var facade = Table(seats);
        var ids = facade.Seats.Select(p => facade.Game.Commanders.Of(p).Single().Card).ToList();

        foreach (var state in Views(facade))
        {
            state.Format.Should().Be("Commander");
            state.LethalCommanderDamage.Should().Be(21, "CR 903.10a");
            state.Players.Should().HaveCount(seats);
            for (var i = 0; i < seats; i++)
            {
                var player = state.Players[i];
                player.Id.Should().Be(facade.Seats[i].Id);

                // CR 903.6 — the commander starts face up in the command zone, which is public.
                var inZone = player.Command!.Cards.Should().ContainSingle().Subject;
                inZone.Should().BeEquivalentTo(new
                {
                    InstanceId = ids[i], Name = Names[i], Zone = "Command", OwnerId = (Guid?)player.Id, IsCommander = true,
                });

                player.Commanders.Should().ContainSingle().Which.Should().BeEquivalentTo(new CommanderDto(
                    CardId: ids[i], Name: Names[i], ColorIdentity: [Identities[i]],
                    CastsFromCommandZone: 0, CommandZoneCastTax: "{0}"));

                // CR 903.10a — one entry per commander of the game, in the players' order.
                player.CommanderDamage.Should().Equal(ids.Select(id => new CommanderDamageDto(id, 0)));
            }
            EveryCard(state).Where(c => c.IsCommander).Select(c => c.InstanceId).Should().BeEquivalentTo(ids,
                "the ninety-nine are not commanders, and a hidden library card is never marked");
        }
    }

    [Fact]
    public void ACommander_IsMarked_InEveryZoneTheViewerCanSeeItIn()
    {
        using var facade = Table(3);
        var owner = facade.Seats[0];
        var commander = owner.Zones.Command.GetCards().Single();

        CardSnapshotDto? Seen(GameStateDto state, ZoneType zone) => (zone switch
        {
            ZoneType.Battlefield => state.Players[0].Battlefield,
            ZoneType.Graveyard => state.Players[0].Graveyard,
            ZoneType.Exile => state.Players[0].Exile,
            ZoneType.Hand => state.Players[0].Hand,
            _ => state.Players[0].Library,
        }).Cards.SingleOrDefault(c => c.InstanceId == commander.InstanceId);

        // CR 903.3 — the designation is the card's: it has it in every public zone.
        foreach (var zone in new[] { ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile })
        {
            facade.Place(owner, commander, zone);
            foreach (var state in Views(facade))
            {
                Seen(state, zone).Should().NotBeNull($"{zone} is public").And.BeEquivalentTo(new { IsCommander = true, Zone = zone.ToString() });
                state.Players[0].Command!.Cards.Should().BeEmpty();
            }
        }

        // CR 400.2 — a hand is its owner's to see; the others get placeholders.
        facade.Place(owner, commander, ZoneType.Hand);
        Seen(facade.GetStateFor(owner.Id)!, ZoneType.Hand)!.IsCommander.Should().BeTrue();
        Seen(facade.GetState(), ZoneType.Hand)!.IsCommander.Should().BeTrue("the spectator view shows every card");
        foreach (var other in facade.Seats.Skip(1))
        {
            var hand = facade.GetStateFor(other.Id)!.Players[0].Hand.Cards;
            hand.Should().ContainSingle().Which.Should().BeEquivalentTo(new { InstanceId = Guid.Empty, IsCommander = false });
        }

        // A library is hidden from every player.
        facade.Place(owner, commander, ZoneType.Library);
        foreach (var player in facade.Seats)
            EveryCard(facade.GetStateFor(player.Id)!).Where(c => c.OwnerId == owner.Id).Should().NotContain(c => c.IsCommander);

        // The list of commanders does not depend on where the card is.
        foreach (var state in Views(facade))
            state.Players[0].Commanders.Should().ContainSingle().Which.Name.Should().Be(Names[0]);
    }

    /// <summary>CR 708.2 — a face-down permanent has no characteristics, and
    /// only its controller may look at it (CR 708.6). It is still the commander
    /// card (CR 903.3), which only a player who may look at it is shown.</summary>
    [Fact]
    public void AFaceDownCommander_IsMarkedOnlyForAPlayerWhoMayLookAtIt()
    {
        using var facade = Table(3);
        var owner = facade.Seats[0];
        var commander = (Permanent)owner.Zones.Command.GetCards().Single();
        facade.Place(owner, commander, ZoneType.Battlefield);
        commander.MarkFaceDown();

        CardSnapshotDto Seen(GameStateDto state) => state.Players[0].Battlefield.Cards.Single();

        Seen(facade.GetStateFor(owner.Id)!).Should().BeEquivalentTo(new { IsFaceDown = true, IsCommander = true, Name = StateSnapshotter.FaceDownName });
        foreach (var other in facade.Seats.Skip(1))
        {
            var theirs = facade.GetStateFor(other.Id)!;
            Seen(theirs).Should().BeEquivalentTo(
                new { IsFaceDown = true, IsCommander = false, Name = StateSnapshotter.FaceDownName });
            // #5008 — nor may the public list of commanders identify it by id.
            theirs.Players[0].Commanders!.Select(c => c.CardId).Should().NotContain(Seen(theirs).InstanceId);
        }
        facade.Game.Commanders.IsCommander(commander).Should().BeTrue("it is the commander whether or not a player may see so");
    }

    /// <summary>CR 903.8 — {2} more for each previous cast from the command
    /// zone, counted per commander (CR 702.124d). The cast itself is
    /// Majik-Gaming/majik#4769; the count is noted here as that cast will.</summary>
    [Fact]
    public void TheTax_IsTwoMoreForEachCastFromTheCommandZone_CountedPerCommander()
    {
        DeckListEntry[][] lists =
        [
            [new("Evie Frye", 1, IsCommander: true), new("Jacob Frye", 1, IsCommander: true), new("Island", 49), new("Swamp", 49)],
            [new("Isamaru, Hound of Konda", 1, IsCommander: true), new("Plains", 99)],
            [new("Ragavan, Nimble Pilferer", 1, IsCommander: true), new("Mountain", 99)],
        ];
        using var facade = GameFacade.Create(new GameSetup(
            lists.Select((list, i) => SeatSetup.FromDeckList($"Seat {i + 1}", list, Cards)).ToList(),
            Cards, new GameOptions { Format = GameFormat.Commander }));
        var partners = facade.Seats[0];
        var evie = partners.Zones.Command.GetCards().Single(c => c.Name == "Evie Frye");

        facade.Game.Commanders.NoteCastFromCommandZone(evie, partners);
        facade.Game.Commanders.NoteCastFromCommandZone(evie, partners);

        foreach (var state in Views(facade))
        {
            state.Players[0].Commanders.Should().BeEquivalentTo(
            [
                new CommanderDto(evie.InstanceId, "Evie Frye", ["Blue"], CastsFromCommandZone: 2, CommandZoneCastTax: "{4}"),
                new CommanderDto(partners.Zones.Command.GetCards().Single(c => c.Name == "Jacob Frye").InstanceId,
                    "Jacob Frye", ["Black"], CastsFromCommandZone: 0, CommandZoneCastTax: "{0}"),
            ], o => o.WithStrictOrdering(), "each partner has its own count (CR 702.124d)");
            state.Players[1].Commanders.Should().ContainSingle().Which.CommandZoneCastTax.Should().Be("{0}");
            state.Players[2].Commanders.Should().ContainSingle().Which.CommandZoneCastTax.Should().Be("{0}");
            // Four commanders at three seats: every player's damage list names all four.
            state.Players.Should().OnlyContain(p => p.CommanderDamage!.Count == 4);
        }
    }

    /// <summary>CR 903.10a — the total is kept per commander and per player,
    /// and a commander can deal it to its owner. How the game counts it as it
    /// is dealt is #4770's; this is what the snapshot shows of the count.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void CommanderDamage_IsListedForEachPlayer_PerCommander(int seats)
    {
        using var facade = Table(seats);
        var first = facade.Seats[0].Zones.Command.GetCards().Single();
        var last = facade.Seats[^1].Zones.Command.GetCards().Single();
        var commanders = facade.Game.Commanders;

        commanders.NoteCombatDamage(first, facade.Seats[^1], 5);
        commanders.NoteCombatDamage(first, facade.Seats[^1], 16);
        commanders.NoteCombatDamage(first, facade.Seats[0], 3);
        commanders.NoteCombatDamage(last, facade.Seats[0], 4);

        foreach (var state in Views(facade))
        {
            int Dealt(int to, ICard by) => state.Players[to].CommanderDamage!.Single(d => d.CommanderId == by.InstanceId).Damage;

            Dealt(seats - 1, first).Should().Be(21);
            Dealt(0, first).Should().Be(3, "a commander's damage to its owner counts (CR 903.10a)");
            Dealt(0, last).Should().Be(4);
            Dealt(seats - 1, last).Should().Be(0);
            state.Players.Should().OnlyContain(p => p.CommanderDamage!.Count == seats);
            state.Players.SelectMany(p => p.CommanderDamage!).Sum(d => d.Damage).Should().Be(28);
            Dealt(seats - 1, first).Should().BeGreaterThanOrEqualTo(state.LethalCommanderDamage!.Value);
        }
    }

    [Fact]
    public void AGameWithoutCommanders_HasAnEmptyCommandZone_AndNoCommanderData()
    {
        using var facade = GameFacade.Create(FacadeSeats.Table(3));

        foreach (var state in Views(facade))
        {
            state.Format.Should().Be("Modern");
            state.LethalCommanderDamage.Should().BeNull("no player loses to commander damage where there are no commanders");
            foreach (var player in state.Players)
            {
                player.Command!.Cards.Should().BeEmpty();
                player.Commanders.Should().BeEmpty();
                player.CommanderDamage.Should().BeEmpty();
            }
            EveryCard(state).Should().NotContain(c => c.IsCommander);
        }
    }

    /// <summary>
    /// The path a client takes to a Commander game: one deck list per seat,
    /// with its commanders marked (CR 903.3), checked by
    /// <see cref="DeckCheck"/> and seated by
    /// <see cref="SeatSetup.FromDeckList"/>; the format is the game's option.
    /// Nothing names a seat.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ADeckListPerSeat_IsCheckedByTheDeckCheck_ThenSeated_AndItsCommandersAreInTheSnapshot(int seats)
    {
        (string Commander, string Land)[] decks =
        [
            ("Isamaru, Hound of Konda", "Plains"), ("Ragavan, Nimble Pilferer", "Mountain"),
            ("Thalia, Guardian of Thraben", "Plains"), ("Kari Zev, Skyship Raider", "Mountain"),
            ("Yawgmoth, Thran Physician", "Swamp"),
        ];
        var lists = decks.Take(seats)
            .Select(d => (IReadOnlyList<DeckListEntry>)[new(d.Commander, 1, IsCommander: true), new(d.Land, 99)])
            .ToList();
        DeckProblemKind[] deckRules =
        [
            DeckProblemKind.DeckSize, DeckProblemKind.TooManyCopies, DeckProblemKind.Commander, DeckProblemKind.PartnerPair,
            DeckProblemKind.ColorIdentity, DeckProblemKind.Sideboard, DeckProblemKind.Banned, DeckProblemKind.NotLegal,
        ];
        foreach (var list in lists)
        {
            DeckCheck.Problems(list, [], GameFormat.Commander, Cards)
                .Should().NotContain(p => deckRules.Contains(p.Kind), "the deck follows CR 903.5");
        }

        using var facade = GameFacade.Create(new GameSetup(
            lists.Select((list, i) => SeatSetup.FromDeckList($"Seat {i + 1}", list, Cards)).ToList(),
            Cards, new GameOptions { Format = GameFormat.Commander }));

        var state = facade.GetState();
        state.Players.Select(p => p.Commanders!.Single().Name).Should().Equal(decks.Take(seats).Select(d => d.Commander));
        state.Players.Should().OnlyContain(p => p.Life == 40 && p.Library.Cards.Count == 99 && p.Command!.Cards.Count == 1);

        // A list that marks no commander: the check says so (CR 903.3), and the game is refused for the same reason.
        var unmarked = lists.Select(l => (IReadOnlyList<DeckListEntry>)l.Select(e => e with { IsCommander = false }).ToList()).ToList();
        DeckCheck.Problems(unmarked[0], [], GameFormat.Commander, Cards)
            .Should().Contain(p => p.Kind == DeckProblemKind.Commander);
        var refused = () => GameFacade.Create(new GameSetup(
            unmarked.Select((list, i) => SeatSetup.FromDeckList($"Seat {i + 1}", list, Cards)).ToList(),
            Cards, new GameOptions { Format = GameFormat.Commander }));
        refused.Should().Throw<ArgumentException>().WithMessage("*names 0 commanders*");
    }
}
