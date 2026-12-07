using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Game;
using Majik.Core.Random;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4779 — the start of a game through the facade and wire commands: the
/// mulligan prompts of every seat in turn order (CR 103.5), the free first
/// mulligan of a multiplayer game (CR 103.5c) and a seating drawn for a seed
/// (CR 806.3).
/// </summary>
[Collection(FuzzCollection.Name)] // serial: shares the full-game driver model
public sealed class MultiplayerStartFacadeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData(2, 1, 1)]
    [InlineData(3, 2, 0)]
    [InlineData(4, 1, 0)]
    [InlineData(5, 4, 0)]
    public Task EverySeat_IsAskedToMulligan_InTurnOrder_AndTheFirstOneIsFreeWithMoreThanTwo(
        int seats, int slot, int cardsToBottom) =>
        EverySeatTakesOneMulligan(FacadeSeats.Table(seats), slot, cardsToBottom);

    /// <summary>A variant with its own rules of the start sets them
    /// (<see cref="GameOptions.StartRules"/>) and the seat count is not asked:
    /// Brawl's free mulligan with two players (CR 103.5c), and the reverse.</summary>
    [Theory]
    [InlineData(2, true, 0)]
    [InlineData(4, false, 1)]
    public Task TheStartRulesOfTheOptions_AreTheGames_WhateverTheSeatCount(
        int seats, bool multiplayerRules, int cardsToBottom)
    {
        var table = FacadeSeats.Table(seats);
        var rules = multiplayerRules ? StartRules.Multiplayer : StartRules.TwoPlayer;
        return EverySeatTakesOneMulligan(
            table with { Options = table.Options with { StartRules = rules } }, slot: 1, cardsToBottom);
    }

    private static async Task EverySeatTakesOneMulligan(GameSetup setup, int slot, int cardsToBottom)
    {
        var seats = setup.Seats.Count;
        var facade = GameFacade.Create(setup);
        var prompts = Channel.CreateUnbounded<PromptDto>();
        using var subscription = facade.SubscribePrompts(p => prompts.Writer.TryWrite(p));
        using var cts = new CancellationTokenSource(Timeout);
        var asked = new List<Guid>();
        var mulliganed = new HashSet<Guid>();
        var bottomed = new Dictionary<Guid, int>();

        await facade.StartFullGameAsync(firstPlayerSlot: slot, maxTurns: 0, rng: new GameRandom(5), ct: cts.Token);
        var game = facade.FullGameTask!;
        while (!game.IsCompleted)
        {
            var read = prompts.Reader.WaitToReadAsync(cts.Token).AsTask();
            if (await Task.WhenAny(read, game) == game) break;
            await read;
            if (!prompts.Reader.TryRead(out var prompt)) continue;

            GameCommand answer;
            if (prompt.ExpectedKinds.Contains(nameof(MulliganCommand)))
            {
                asked.Add(prompt.PlayerId);
                // Every seat takes one mulligan, then keeps.
                answer = new MulliganCommand(Keep: !mulliganed.Add(prompt.PlayerId));
            }
            else
            {
                prompt.ExpectedKinds.Should().Contain(nameof(ChooseCardsToBottomCommand));
                var hand = facade.GetStateFor(prompt.PlayerId)!.Players.Single(p => p.Id == prompt.PlayerId).Hand.Cards;
                bottomed[prompt.PlayerId] = cardsToBottom;
                answer = new ChooseCardsToBottomCommand(hand.Take(cardsToBottom).Select(c => c.InstanceId).ToList());
            }
            await facade.SubmitAsync(answer with { PlayerId = prompt.PlayerId }, cts.Token);
        }
        await game;

        var turnOrder = Enumerable.Range(0, seats).Select(i => facade.Seats[(slot + i) % seats].Id).ToList();
        asked.Should().Equal(turnOrder.SelectMany(id => new[] { id, id }),
            "CR 103.5: each player in turn order from the starting player; each was asked twice");
        bottomed.Keys.Should().BeEquivalentTo(cardsToBottom > 0 ? turnOrder : [],
            "CR 103.5c: the first mulligan costs a card only in a two-player game");
        foreach (var player in facade.Seats)
        {
            player.Zones.Hand.GetCards().Should().HaveCount(7 - cardsToBottom);
        }
    }

    [Fact]
    public void ASeatingSeed_SeatsThePlayersAtRandom_AndTheHostFindsItsSeats()
    {
        var setup = FacadeSeats.Table(5);
        var seatings = Enumerable.Range(0, 12)
            .Select(seed => GameFacade.Create(setup with { SeatingSeed = seed }))
            .ToList();

        foreach (var facade in seatings)
        {
            facade.SeatsAsSetUp.Select(p => p.Name).Should().Equal(setup.Seats.Select(s => s.Name));
            // By id: the same players, seated in some order.
            facade.Seats.Select(p => p.Id).Should().BeEquivalentTo(facade.SeatsAsSetUp.Select(p => p.Id));
            // Each player sits with the deck their seat was given.
            for (var i = 0; i < 5; i++)
            {
                facade.SeatsAsSetUp[i].Zones.Library.GetCards().Should().OnlyContain(c => c.Name == FacadeSeats.LandOf(i));
            }
        }
        seatings.Select(f => string.Join(',', f.Seats.Select(p => p.Name))).Distinct().Count()
            .Should().BeGreaterThan(2, "CR 806.3: the seating is random");

        var listed = GameFacade.Create(setup);
        listed.Seats.Select(p => p.Name).Should().Equal(setup.Seats.Select(s => s.Name), "no seed: the setup fixes the seating");
        listed.SeatsAsSetUp.Should().Equal(listed.Seats);

        foreach (var facade in seatings) facade.Dispose();
        listed.Dispose();
    }
}
