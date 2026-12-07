using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4767 — a client builds a Commander game through
/// <see cref="GameFacade.Create(GameSetup)"/>: the format is the option, each
/// seat names its commander (CR 903.3), and the game starts as CR 903.6 and
/// 903.7 say.
/// </summary>
[Collection(FuzzCollection.Name)] // serial: shares the full-game driver model
public sealed class CommanderGameThroughTheFacadeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static readonly string[] Commanders =
    [
        "Isamaru, Hound of Konda", "Ragavan, Nimble Pilferer", "Thalia, Guardian of Thraben",
        "Kari Zev, Skyship Raider", "Yawgmoth, Thran Physician",
    ];

    private static ICard Shell(string name) =>
        DeckCardShellBuilder.Build(EmbeddedCardRepository.Shared.GetByName(name)!);

    internal static GameSetup Table(int seats, GameFormat format = GameFormat.Commander) => new(
        Enumerable.Range(0, seats).Select(i =>
        {
            var commander = Shell(Commanders[i]);
            ICard[] deck = [commander, .. Enumerable.Range(0, 99).Select(_ => Shell("Mountain"))];
            return new SeatSetup($"Seat {i + 1}", deck) { Commanders = [commander] };
        }).ToList(),
        EmbeddedCardRepository.Shared,
        new GameOptions { Format = format });

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Create_StartsEachSeatAt40_WithItsCommanderInTheCommandZone(int seats)
    {
        using var facade = GameFacade.Create(Table(seats));

        facade.Format.Should().Be(GameFormat.Commander);
        facade.Seats.Should().HaveCount(seats);
        for (var i = 0; i < seats; i++)
        {
            var player = facade.Seats[i];
            player.LifeTotal.Should().Be(40, "CR 903.7");
            player.Zones.Command.GetCards().Should().ContainSingle("CR 903.6").Which.Name.Should().Be(Commanders[i]);
            player.Zones.Library.Count.Should().Be(99);
            facade.Game.Commanders.Of(player).Should().ContainSingle()
                .Which.Card.Should().Be(player.Zones.Command.GetCards().Single().InstanceId);
            foreach (var viewer in facade.Seats)
                facade.GetStateFor(viewer.Id)!.Players[i].Life.Should().Be(40);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task AFullGame_PlaysItsFirstTurns_WithEveryCommanderStillInItsCommandZone(int seats)
    {
        using var facade = GameFacade.Create(Table(seats));
        foreach (var player in facade.Seats) facade.ReplaceAgent(player.Id, new DeterministicBotAgent());

        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: seats, rng: new GameRandom(3));
        await facade.FullGameTask!.WaitAsync(Timeout);

        for (var i = 0; i < seats; i++)
        {
            var player = facade.Seats[i];
            player.HasLost.Should().BeFalse();
            player.LifeTotal.Should().Be(40);
            // Casting it from there is #4769.
            player.Zones.Command.GetCards().Should().ContainSingle().Which.Name.Should().Be(Commanders[i]);
            player.Zones.Hand.Count.Should().BeGreaterThan(0, "the opening hand came from the 99");
            new[] { ZoneType.Library, ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile }
                .Sum(zone => player.Zones.GetZone(zone).Count).Should().Be(99);
        }
    }

    [Fact]
    public void Create_RefusesACommanderGameWithoutCommanders_AndCommandersInAnotherFormat()
    {
        var noCommanders = () => GameFacade.Create(new GameSetup(
            [new SeatSetup("A", [Shell("Mountain")]), new SeatSetup("B", [Shell("Mountain")])],
            EmbeddedCardRepository.Shared, new GameOptions { Format = GameFormat.Commander }));
        noCommanders.Should().Throw<ArgumentException>().WithMessage("*names 0 commanders*");

        var modern = () => GameFacade.Create(Table(3, GameFormat.Modern));
        modern.Should().Throw<ArgumentException>().WithMessage("*Modern has none*");
    }

    [Fact]
    public void ADeckListThatMarksItsCommanders_IsCheckedAndSeated_FromTheOneList()
    {
        // The list DeckValidator checks is the list the seat is built from: the
        // commander is marked once (DeckListEntry.IsCommander, CR 903.3).
        DeckListEntry[][] lists =
        [
            [new("Evie Frye", 1, IsCommander: true), new("Jacob Frye", 1, IsCommander: true), new("Island", 49), new("Swamp", 49)],
            [new("Isamaru, Hound of Konda", 1, IsCommander: true), new("Plains", 99)],
            [new("Ragavan, Nimble Pilferer", 1, IsCommander: true), new("Mountain", 99)],
        ];
        var cards = EmbeddedCardRepository.Shared;
        foreach (var list in lists)
            DeckValidator.Check(list, [], GameFormat.Commander, cards).Should().BeEmpty();

        using var facade = GameFacade.Create(new GameSetup(
            lists.Select((list, i) => SeatSetup.FromDeckList($"Seat {i + 1}", list, cards)).ToList(),
            cards, new GameOptions { Format = GameFormat.Commander }));

        facade.Seats[0].Zones.Command.GetCards().Select(c => c.Name).Should().Equal("Evie Frye", "Jacob Frye");
        facade.Seats[0].Zones.Library.Count.Should().Be(98, "CR 702.124b: both commanders are of the 100");
        facade.Seats[1].Zones.Command.GetCards().Should().ContainSingle().Which.Name.Should().Be("Isamaru, Hound of Konda");
        facade.Seats[2].Zones.Library.Count.Should().Be(99);
        facade.Game.Commanders.Commanders.Should().HaveCount(4);
        facade.Game.Commanders.Of(facade.Seats[0]).Select(c => c.IdentityAtStart)
            .Should().Equal(Majik.Core.ValueObjects.ColorSet.Blue, Majik.Core.ValueObjects.ColorSet.Black);

        // A list with no marked commander seats none, which a Commander game refuses.
        var unmarked = () => GameFacade.Create(new GameSetup(
            lists.Select((list, i) => SeatSetup.FromDeckList($"Seat {i + 1}",
                list.Select(e => e with { IsCommander = false }).ToList(), cards)).ToList(),
            cards, new GameOptions { Format = GameFormat.Commander }));
        unmarked.Should().Throw<ArgumentException>().WithMessage("*names 0 commanders*");
    }

    [Fact]
    public void TheTwoNameCreate_RefusesACommanderGame_WithTheReason()
    {
        var twoNames = () => GameFacade.Create("a", "b", [Shell("Mountain")], [Shell("Mountain")],
            cardRepo: EmbeddedCardRepository.Shared, format: GameFormat.Commander);

        twoNames.Should().Throw<ArgumentException>().WithMessage("*names 0 commanders*CR 903.3*");
    }
}
