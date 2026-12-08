using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4778 — CR 104.3a, 800.4: a player concedes a game of three or four through
/// the facade and the game goes on without them; the result is a standing, in
/// the snapshot and in the game's result. Full games, every seat answered
/// through the wire commands.
/// </summary>
[Collection(FuzzCollection.Name)] // serial: shares the full-game driver model
public sealed class GameFacadeLeavingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private sealed class Table
    {
        public required GameFacade Facade { get; init; }
        public List<EventDto> Events { get; } = new();
        public IReadOnlyList<Player> Seats => Facade.Seats;

        public List<EventDto> EventsOf(string type)
        {
            lock (Events) return Events.Where(e => e.Type == type).ToList();
        }

        /// <summary>
        /// Play the game: every prompt is answered plainly (keep, discard down,
        /// pass). <paramref name="before"/> sees each prompt first and returns
        /// true when it has dealt with it (its seat was closed).
        /// </summary>
        public async Task<GameDriver.GameResult> PlayAsync(int maxTurns, Func<PromptDto, Task<bool>> before)
        {
            var prompts = Channel.CreateUnbounded<PromptDto>();
            using var subscription = Facade.SubscribePrompts(p => prompts.Writer.TryWrite(p));
            using var cts = new CancellationTokenSource(Timeout);
            await Facade.StartFullGameAsync(maxTurns: maxTurns, rng: new GameRandom(11), ct: cts.Token);
            var game = Facade.FullGameTask!;

            while (!game.IsCompleted)
            {
                var read = prompts.Reader.WaitToReadAsync(cts.Token).AsTask();
                if (await Task.WhenAny(read, game) == game) break;
                await read;
                if (!prompts.Reader.TryRead(out var prompt)) continue;
                if (await before(prompt)) continue;
                if (Facade.RemoteAgentOf(prompt.PlayerId).IsClosed) continue;

                GameCommand answer = prompt.ExpectedKinds.Contains(nameof(MulliganCommand)) ? new MulliganCommand(Keep: true)
                    : CleanupDiscardAnswer.For(prompt) is { } discard ? discard
                    : new PassPriorityCommand();
                await Facade.SubmitAsync(answer with { PlayerId = prompt.PlayerId }, cts.Token);
            }

            return await game.WaitAsync(Timeout);
        }
    }

    private static Table NewTable(int seats)
    {
        var table = new Table { Facade = GameFacade.Create(FacadeSeats.Table(seats)) };
        table.Facade.Subscribe(e => { lock (table.Events) table.Events.Add(e); });
        return table;
    }

    private static bool IsPriorityOf(PromptDto prompt, Player player) =>
        prompt.PlayerId == player.Id && prompt.ExpectedKinds.Contains(nameof(PassPriorityCommand));

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Concede_WithTwoOrMoreOthers_TheGameGoesOnWithoutThatPlayer(int seats)
    {
        var table = NewTable(seats);
        var facade = table.Facade;
        var conceder = table.Seats[1];
        var others = table.Seats.Where(p => !ReferenceEquals(p, conceder)).ToList();
        Task? conceded = null;

        // The second seat concedes during the first turn, while the first
        // seat is being asked: the game takes it up as it goes on.
        var result = await table.PlayAsync(maxTurns: 2 * seats, before: prompt =>
        {
            if (conceded is null && IsPriorityOf(prompt, table.Seats[0])) conceded = facade.ConcedeAsync(conceder.Id);
            return Task.FromResult(false);
        });

        await conceded!.WaitAsync(Timeout);
        conceder.HasLost.Should().BeTrue("CR 104.3a");
        others.Should().OnlyContain(p => !p.HasLost);
        result.Winner.Should().BeNull("CR 104.2a: two or more players are still in the game");
        result.TurnsPlayed.Should().Be(2 * seats, "the game went on to the turn limit");
        facade.RemoteAgentOf(conceder.Id).IsClosed.Should().BeTrue();
        foreach (var other in others) facade.RemoteAgentOf(other.Id).IsClosed.Should().BeFalse("only the leaver's seat is closed");

        var lost = table.EventsOf(nameof(PlayerLostEvent)).Should().ContainSingle().Subject;
        var payload = lost.Payload.Deserialize<PlayerLostPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        payload.Should().Be(new PlayerLostPayload(conceder.Id, "Conceded", 1));
        table.EventsOf(nameof(TurnStartedEvent))
            .Select(e => e.Payload.GetProperty("playerId").GetGuid())
            .Should().NotContain(conceder.Id, "CR 800.4k: the turn of a player who has left does not begin")
            .And.HaveCount(2 * seats);

        // CR 800.4a — nothing the player owns is in the game.
        foreach (var zone in new[] { ZoneType.Library, ZoneType.Hand, ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Exile })
            conceder.Zones.GetZone(zone).GetCards().Should().BeEmpty();

        var state = facade.GetStateFor(others[0].Id)!;
        state.Players.Single(p => p.Id == conceder.Id).HasLost.Should().BeTrue();
        state.Players.Single(p => p.Id == conceder.Id).Library.Cards.Should().BeEmpty();
        state.Standing.Should().NotBeNull();
        state.Standing!.WinnerId.Should().BeNull();
        state.Standing.Rows.Select(r => (r.PlayerId, r.Place, r.Left, r.LeftOnTurn)).Should().Equal(
            others.Select(p => (p.Id, 1, (string?)null, (int?)null))
                .Append((conceder.Id, seats, "Conceded", 1)));
        result.Standing.Rows.Select(r => (r.Player.Id, r.Place)).Should().Equal(
            state.Standing.Rows.Select(r => (r.PlayerId, r.Place)));
    }

    [Fact]
    public async Task Concessions_OneAfterAnother_LeaveTheLastPlayerTheWinner_AndTheStandingInOrder()
    {
        var table = NewTable(3);
        var facade = table.Facade;
        var (first, second, third) = (table.Seats[0], table.Seats[1], table.Seats[2]);
        Task? secondConceded = null;
        Task? thirdConceded = null;

        var result = await table.PlayAsync(maxTurns: 20, before: async prompt =>
        {
            if (secondConceded is null && IsPriorityOf(prompt, first))
            {
                secondConceded = facade.ConcedeAsync(second.Id);
                return false;
            }
            // Turn 4 is the first seat's again (the second seat's turn did not
            // begin): now the third seat concedes, and the game is over.
            if (thirdConceded is null && second.HasLost && facade.GetState().TurnNumber >= 4 && IsPriorityOf(prompt, first))
            {
                thirdConceded = facade.ConcedeAsync(third.Id);
                await thirdConceded.WaitAsync(Timeout);
                return true;
            }
            return false;
        });

        await secondConceded!.WaitAsync(Timeout);
        result.Winner.Should().BeSameAs(first, "CR 104.2a: every other player has left the game");
        result.Standing.Winner.Should().BeSameAs(first);
        result.Standing.Rows.Select(r => (r.Player.Name, r.Place, r.Left)).Should().Equal(
            (first.Name, 1, null), (third.Name, 2, LeaveReason.Conceded), (second.Name, 3, LeaveReason.Conceded));
        result.Standing.Rows[1].LeftOnTurn.Should().BeGreaterThanOrEqualTo(4);
        result.Standing.Rows[2].LeftOnTurn.Should().Be(1);
        table.EventsOf(nameof(PlayerLostEvent))
            .Select(e => (e.Payload.GetProperty("playerId").GetGuid(), e.Payload.GetProperty("reason").GetString()))
            .Should().Equal((second.Id, "Conceded"), (third.Id, "Conceded"));
        var state = facade.GetStateFor(first.Id)!;
        state.Standing!.WinnerId.Should().Be(first.Id);
        foreach (var player in table.Seats) facade.RemoteAgentOf(player.Id).IsClosed.Should().BeTrue("the game is over");
        // CR 104.2a — the game ended as the third seat left: nothing more was done to it.
        third.Zones.Library.GetCards().Should().NotBeEmpty();
        second.Zones.Library.GetCards().Should().BeEmpty("CR 800.4a: the second seat left a game that went on");
    }

    [Fact]
    public async Task ATwoPlayerGame_HasAStandingOfTwoRows()
    {
        var table = NewTable(2);
        var facade = table.Facade;
        var (alice, bob) = (table.Seats[0], table.Seats[1]);
        Task? conceded = null;

        var result = await table.PlayAsync(maxTurns: 10, before: async prompt =>
        {
            if (conceded is not null || !IsPriorityOf(prompt, alice)) return false;
            conceded = facade.ConcedeAsync(bob.Id);
            await conceded.WaitAsync(Timeout);
            return true;
        });

        result.Winner.Should().BeSameAs(alice);
        result.Standing.Rows.Select(r => (r.Player.Name, r.Place, r.Left, r.LeftOnTurn)).Should().Equal(
            (alice.Name, 1, null, null), (bob.Name, 2, LeaveReason.Conceded, 1));
        bob.Zones.Library.GetCards().Should().NotBeEmpty("CR 104.2a: the game is over; nothing leaves it");
        var lost = table.EventsOf(nameof(PlayerLostEvent)).Should().ContainSingle().Subject;
        lost.Payload.GetProperty("reason").GetString().Should().Be("Conceded");
    }
}
