using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.StateMachine;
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

    /// <summary>
    /// majik#5037 — CR 800.4a where a player's battlefield is what they
    /// control: what the leaver owns is found on every side, what an effect
    /// gave them goes back, and what they still control is exiled. The spells
    /// are cast through the wire commands; Bob is the player who concedes.
    /// </summary>
    [Fact]
    public async Task Concede_TakesWhatTheLeaverOwns_GivesBackWhatTheyTook_AndExilesWhatTheyStillControl()
    {
        using var faults = EngineDiagnostics.Collect();
        var repo = new EmbeddedCardRepository();
        SeatSetup Seat(string name, params string[] cards) => new(name,
            cards.Concat(Enumerable.Repeat("Wastes", 20))
                .Select(card => (ICard)DeckCardShellBuilder.Build(repo.GetByName(card)!)).ToList());
        var table = new Table
        {
            Facade = GameFacade.Create(new GameSetup(
                [
                    Seat("Alice", "Mountain", "Mountain", "Mountain", "Mountain", "Malevolent Whispers"),
                    Seat("Bob", "Island", "Island", "Island", "Island", "Swamp", "Swamp", "Plains", "Plains",
                        "Savannah Lions", "Welcome to the Fold", "Raise the Alarm"),
                    Seat("Carol", "Grizzly Bears", "Hill Giant"),
                ],
                repo,
                new GameOptions())),
        };
        var facade = table.Facade;
        var (alice, bob, carol) = (table.Seats[0], table.Seats[1], table.Seats[2]);

        // The position: the permanents and cards leave the library; a spell is
        // put into its caster's hand in the upkeep of the turn it is cast, so
        // no earlier discard takes it.
        ICard Take(Player player, string name)
        {
            var card = player.Zones.Library.GetCards().First(c => c.Name == name);
            player.Zones.Library.RemoveCard(card);
            return card;
        }
        Card Put(Player player, string name, ZoneType zone) => (Card)facade.Place(player, Take(player, name), zone);
        for (var i = 0; i < 4; i++) Put(alice, "Mountain", ZoneType.Battlefield);
        foreach (var land in new[] { "Island", "Island", "Island", "Island", "Swamp", "Swamp", "Plains", "Plains" })
            Put(bob, land, ZoneType.Battlefield);
        var bobsLions = Put(bob, "Savannah Lions", ZoneType.Battlefield);
        var carolsBears = Put(carol, "Grizzly Bears", ZoneType.Battlefield);
        // Carol's card, on the battlefield under Bob's control since it entered
        // on an earlier turn: no effect gives him control of it.
        var carolsGiant = (Card)facade.Place(bob, Take(carol, "Hill Giant"), ZoneType.Battlefield);
        var whispers = Take(alice, "Malevolent Whispers");
        var fold = Take(bob, "Welcome to the Fold");
        var alarm = Take(bob, "Raise the Alarm");

        var casts = new Queue<(Player Caster, int Turn, ICard Spell, ICard? Target)>(
        [
            (bob, 2, fold, carolsBears),
            (bob, 2, alarm, null),
            (alice, 4, whispers, bobsLions),
        ]);
        ICard? target = null;
        Task? conceded = null;
        List<Card>? tokens = null;
        var deaths = new List<string>();
        var checkedAfter = false;
        var (aliceLife, carolLife) = (0, 0);

        await table.PlayAsync(maxTurns: 4, before: async prompt =>
        {
            async Task<bool> Send(GameCommand command)
            {
                await facade.SubmitAsync(command with { PlayerId = prompt.PlayerId });
                return true;
            }

            if (prompt.ExpectedKinds.Contains(nameof(ChooseTargetsCommand)))
                return await Send(new ChooseTargetsCommand([target!.InstanceId]));
            if (prompt.ExpectedKinds.Contains(nameof(ChooseManaCommand)))
                return await Send(new ChooseManaCommand(Array.Empty<Guid>()));
            if (prompt.ExpectedKinds.Contains(nameof(DeclareAttackersCommand)))
                return await Send(new DeclareAttackersCommand(Array.Empty<AttackerDeclarationDto>()));
            if (!prompt.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return false;

            if (conceded is not null && !checkedAfter)
            {
                checkedAfter = true;
                // The first priority prompt after the concession: the game took
                // it up before giving anyone priority (CR 117.5). The task that
                // says so resumes on another thread, so wait for it (#5209).
                bob.HasLost.Should().BeTrue("CR 104.3a");
                await conceded.WaitAsync(Timeout);
                facade.ActivePlayerId.Should().Be(alice.Id, "still the turn Bob conceded in");

                // Owned, whoever controls it: it left the game.
                bobsLions.HasLeftTheGame.Should().BeTrue("CR 800.4a: Bob owns the Lions that Alice had taken");
                tokens.Should().HaveCount(2).And.OnlyContain(t => t.HasLeftTheGame, "CR 800.4a: Bob's tokens");
                // Taken by an effect: the effect ended.
                carolsBears.Controller.Should().BeSameAs(carol, "CR 800.4a: Welcome to the Fold ended");
                carol.Zones.Battlefield.GetCards().Should().Contain(carolsBears);
                // Still his after that: exiled, to its owner's exile.
                carolsGiant.Zone.Should().Be(ZoneType.Exile, "CR 800.4a: it entered under Bob's control");
                carol.Zones.Exile.GetCards().Should().Contain(carolsGiant);

                bob.Zones.Battlefield.GetCards().Should().BeEmpty();
                table.Seats.SelectMany(p => p.Zones.Battlefield.GetCards())
                    .Should().NotContain(c => ReferenceEquals(c.Owner, bob));
                var shown = facade.GetStateFor(alice.Id)!.Players.Single(p => p.Id == carol.Id);
                shown.Battlefield.Cards.Select(c => c.InstanceId).Should().Equal(carolsBears.InstanceId);
                shown.Exile.Cards.Select(c => c.InstanceId).Should().Equal(carolsGiant.InstanceId);
                deaths.Should().BeEmpty("leaving the game puts no permanent into a graveyard: nothing dies");
                (alice.LifeTotal, carol.LifeTotal).Should().Be((aliceLife, carolLife));
                return false;
            }

            var asked = table.Seats.Single(p => p.Id == prompt.PlayerId);
            if (facade.ActivePlayerId != asked.Id) return false;
            if (casts.TryPeek(out var due) && ReferenceEquals(due.Caster, asked)
                && facade.CurrentPhase == StepStateType.Upkeep && facade.GetState().TurnNumber == due.Turn)
            {
                foreach (var cast in casts.Where(c => c.Turn == due.Turn && !asked.Zones.Hand.ContainsCard(c.Spell)))
                    facade.Place(asked, cast.Spell, ZoneType.Hand);
                return false;
            }
            if (facade.CurrentPhase != StepStateType.PreCombatMain || facade.LiveStack.Count > 0) return false;
            if (casts.TryPeek(out var next))
            {
                if (!ReferenceEquals(next.Caster, asked) || facade.GetState().TurnNumber != next.Turn) return false;
                casts.Dequeue();
                target = next.Target;
                return await Send(new CastSpellCommand(next.Spell.InstanceId, Array.Empty<Guid>(), null, null));
            }
            if (conceded is null)
            {
                // The position as Bob concedes.
                carolsBears.Controller.Should().BeSameAs(bob, "Bob took them for good");
                carolsGiant.Controller.Should().BeSameAs(bob, "it entered under his control");
                bobsLions.Controller.Should().BeSameAs(alice, "Alice took them until end of turn");
                tokens = bob.Zones.Battlefield.GetCards().OfType<Card>()
                    .Where(c => c is Permanent { IsToken: true }).ToList();
                (aliceLife, carolLife) = (alice.LifeTotal, carol.LifeTotal);
                facade.EventBus.Subscribe<CardMovedEvent>(e =>
                {
                    if (e is { FromZone: ZoneType.Battlefield, ToZone: ZoneType.Graveyard }) deaths.Add(e.Card.Name);
                });
                conceded = facade.ConcedeAsync(bob.Id);
            }
            return false;
        });

        casts.Should().BeEmpty("every spell was cast");
        checkedAfter.Should().BeTrue("the game went on after the concession");
        await conceded!.WaitAsync(Timeout);
        faults.Faults.Should().BeEmpty();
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
