using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// #4767 — the Commander invariant (CR 903.3) finds nothing in a Commander game
/// as it is built, at three and four seats, and finds a commander card that is
/// in two zones or in none. The broken states are made by hand.
/// </summary>
public class CommanderInvariantTests
{
    private static readonly string[] Commanders =
    [
        "Isamaru, Hound of Konda", "Ragavan, Nimble Pilferer", "Thalia, Guardian of Thraben", "Kari Zev, Skyship Raider",
    ];

    private static ICard Shell(string name) =>
        DeckCardShellBuilder.Build(EmbeddedCardRepository.Shared.GetByName(name)!);

    private static (GameFacade Facade, InvariantMonitor Monitor) Table(int seats)
    {
        var monitor = new InvariantMonitor();
        var facade = GameFacade.Create(new GameSetup(
            Enumerable.Range(0, seats).Select(i =>
            {
                var commander = Shell(Commanders[i]);
                return new SeatSetup($"Seat {i + 1}", [commander, Shell("Mountain"), Shell("Mountain")]) { Commanders = [commander] };
            }).ToList(),
            EmbeddedCardRepository.Shared,
            new GameOptions { Format = GameFormat.Commander, Observers = [monitor] }));
        return (facade, monitor);
    }

    private static InvariantContext Context(GameFacade facade) => new()
    {
        Services = facade.Seats[0].Game!.Services,
        Players = facade.Seats,
        StartingCards = new Dictionary<Guid, (string Name, Player Owner)>(),
        Commanders = facade.Seats[0].Game!.Commanders,
        Step = StepStateType.PreCombatMain,
        Turn = 1,
    };

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void ACommanderGameAsBuilt_BreaksNoInvariant(int seats)
    {
        var (facade, monitor) = Table(seats);
        using var _ = facade;

        monitor.GameEnded(); // one check of every invariant, on the built game

        monitor.ChecksRun.Should().BeGreaterThan(0);
        monitor.Violations.Should().BeEmpty();
        new CommanderInvariant().Check(Context(facade)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void ACommanderInTwoZones_OrInNone_IsFound(int seats)
    {
        var (facade, _) = Table(seats);
        using var __ = facade;
        var first = facade.Seats[0];
        var last = facade.Seats[seats - 1];

        first.Zones.Graveyard.AddCard(first.Zones.Command.GetCards().Single());
        last.Zones.Command.RemoveCard(last.Zones.Command.GetCards().Single());

        new CommanderInvariant().Check(Context(facade)).Select(f => f.Kind)
            .Should().BeEquivalentTo("commander-in-two-zones", "commander-in-no-zone");
    }

    [Fact]
    public void AGameWithoutCommanders_HasNothingToCheck()
    {
        using var facade = GameFacade.Create("A", "B", Array.Empty<ICard>(), Array.Empty<ICard>());

        new CommanderInvariant().Check(Context(facade)).Should().BeEmpty();
    }

    // ── #4768: no commander is left in a graveyard or exile unasked (CR 704.6d) ──

    private static InvariantContext AtPriority(GameFacade facade)
    {
        var context = Context(facade);
        context.Point = CheckPoint.Priority;
        return context;
    }

    [Theory]
    [InlineData(ZoneType.Graveyard)]
    [InlineData(ZoneType.Exile)]
    public void ACommanderInAGraveyardOrExile_ThatItsOwnerWasNotAskedAbout_IsFound(ZoneType zone)
    {
        var (facade, _) = Table(3);
        using var __ = facade;
        var owner = facade.Seats[1];
        var commander = owner.Zones.Command.GetCards().Single();
        owner.Zones.Command.RemoveCard(commander);
        owner.Zones.GetZone(zone).AddCard(commander);

        new CommanderLeftBehindInvariant().Check(AtPriority(facade)).Select(f => f.Kind)
            .Should().Equal("commander-owner-not-asked");

        // Its owner answered: it stays, and nothing is wrong.
        owner.Game!.Commanders.NoteOwnerLeftItThere(commander);
        new CommanderLeftBehindInvariant().Check(AtPriority(facade)).Should().BeEmpty();
    }

    [Fact]
    public void ACommanderInItsCommandZone_OrAGameWithoutCommanders_HasNothingToFind()
    {
        var (facade, _) = Table(4);
        using var __ = facade;
        new CommanderLeftBehindInvariant().Check(AtPriority(facade)).Should().BeEmpty();

        using var modern = GameFacade.Create("A", "B", Array.Empty<ICard>(), Array.Empty<ICard>());
        new CommanderLeftBehindInvariant().Check(AtPriority(modern)).Should().BeEmpty();
    }
}
