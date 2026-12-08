using Majik.Core.Cards;
using Majik.Core.Game;

namespace Majik.Core.Api.Tests;

/// <summary>
/// The facade tests' names for the first two seats, and the tables they build.
/// The facade itself keeps its seats by player id.
/// </summary>
internal static class FacadeSeats
{
    /// <summary>One basic land per seat, so a card's name says whose it is.</summary>
    private static readonly string[] Lands = ["Plains", "Island", "Swamp", "Mountain", "Forest", "Wastes"];

    private static readonly string[] Names = ["Alice", "Bob", "Carol", "Dave", "Erin", "Frank"];

    public static RemoteAgent AliceAgent(this GameFacade facade) => facade.RemoteAgentOf(facade.Seats[0].Id);

    public static RemoteAgent BobAgent(this GameFacade facade) => facade.RemoteAgentOf(facade.Seats[1].Id);

    public static string LandOf(int seat) => Lands[seat];

    /// <summary>A game of <paramref name="seats"/> hand-made decks, each one basic land.</summary>
    public static GameSetup Table(int seats, int deckSize = 30) => new(
        Enumerable.Range(0, seats)
            .Select(i => new SeatSetup(Names[i],
                Enumerable.Range(0, deckSize).Select(_ => (ICard)new Land(Lands[i])).ToList()))
            .ToList(),
        Cards: null,
        new GameOptions());

    public static GameSetup EmptyTwoSeats(string first = "Alice", string second = "Bob") => new(
        [new SeatSetup(first, Array.Empty<ICard>()), new SeatSetup(second, Array.Empty<ICard>())],
        Cards: null,
        new GameOptions());
}
