using FluentAssertions;
using Majik.Core.Game;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5035 — CR 103.1: when no one chose, the starting player is drawn at random
/// from the game's seed, at every number of seats.
/// </summary>
public sealed class StartingPlayerDrawTests
{
    private static readonly int[] Seeds =
        [.. Enumerable.Range(1, 1000), 0, -1, -7919, int.MinValue, int.MaxValue];

    /// <summary>The draw is part of what a seed means: seeded games and replays
    /// begin with it, so its values are pinned.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void TheDraw_IsTheSeedsFirstValueOverTheSeats(int seats)
    {
        foreach (var seed in Seeds)
        {
            GameFacade.FirstPlayerSlot(seed, seats).Should().Be(new System.Random(seed).Next(seats), "seed {0}", seed);
        }
    }

    [Fact]
    public void TheBotsTwoSeatCoinFlip_IsTheSameDraw()
    {
        foreach (var seed in Seeds)
        {
            Majik.Bot.BotSeat.FirstPlayerSlot(seed).Should().Be(GameFacade.FirstPlayerSlot(seed, 2), "seed {0}", seed);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void EverySeat_CanBeDrawn(int seats)
    {
        var drawn = Enumerable.Range(1, 1000).Select(seed => GameFacade.FirstPlayerSlot(seed, seats));

        drawn.Distinct().Should().BeEquivalentTo(Enumerable.Range(0, seats));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void ATableNoGameSeats_IsRefused(int seats)
    {
        var draw = () => GameFacade.FirstPlayerSlot(seed: 1, seats);

        draw.Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary>One seed may draw both the seating (CR 806.3) and the starting
    /// player: the two draws must not follow each other, or the same listed
    /// player begins far more often than the others.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void WithOneSeedForSeatingAndStart_EveryListedPlayerBeginsAboutAsOften(int seats)
    {
        const int games = 600;
        var setup = FacadeSeats.Table(seats, deckSize: 0);
        var begins = new int[seats];

        for (var seed = 1; seed <= games; seed++)
        {
            using var facade = GameFacade.Create(setup with { SeatingSeed = seed });
            var first = facade.Seats[GameFacade.FirstPlayerSlot(seed, seats)];
            begins[facade.SeatsAsSetUp.ToList().IndexOf(first)]++;
        }

        var share = games / seats;
        begins.Should().OnlyContain(n => n > share * 3 / 4 && n < share * 5 / 4, "CR 103.1: the starting player is random");
    }
}
