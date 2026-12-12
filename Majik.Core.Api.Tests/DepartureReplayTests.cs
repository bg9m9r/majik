using System.Text.Json;
using System.Text.RegularExpressions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

[Collection(FuzzCollection.Name)]
public sealed class DepartureReplayTests
{
    private const int Seed = 736;

    private static GameFacade Table() => GameFacade.Create(FacadeSeats.Table(3));

    private static GameSnapshot Save(GameFacade table) =>
        JsonSerializer.Deserialize<GameSnapshot>(JsonSerializer.Serialize(table.SaveSnapshot()))!;

    private static IEnumerable<DepartureInput> Inputs(GameFacade table) =>
        table.Log.Actions.Select(a => a.Command).OfType<LoggedDeparture>().Select(d => d.Input);

    private static string Position(GameFacade table) =>
        Regex.Replace(StateFingerprint.Of(table.Seats, table.LiveStack, table.Triggers.PendingCount),
            "#[a-f0-9]{6}", "") + string.Join("/", table.Game.Departures.Select(d =>
            $"{d.Player.Name}:{d.Reason}:{d.Turn}:{d.Order}")) + table.Standing.Winner?.Name;

    private static async Task Keep(GameFacade table, int seat) =>
        await table.SubmitAsync(new MulliganCommand(true) { PlayerId = table.Seats[seat].Id }).WaitAsync(HangGuard.Bound);

    [Fact]
    public async Task LeavingThePriorityWaitDoesNotPassForTheNextSeat()
    {
        using var table = Table();
        await table.StartAsync();
        var next = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = table.SubscribePrompts(p => next.TrySetResult(p.PlayerId));
        await table.ConcedeAsync(table.Alice.Id).WaitAsync(HangGuard.Bound);
        Assert.Equal(table.Bob.Id, await next.Task.WaitAsync(HangGuard.Bound));
        Assert.IsType<LoggedDeparture>(Assert.Single(table.Log.Actions).Command);
        await table.ConcedeAsync(table.Bob.Id).WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task DuplicateThroughPublicationJoinsOnlyItsDeparture()
    {
        using var table = Table();
        Task? duplicate = null;
        bool? finishedInside = null;
        table.EventBus.Subscribe<PlayerLostEvent>(e =>
        {
            duplicate = table.ConcedeAsync(e.Player.Id);
            finishedInside = duplicate.IsCompleted;
        });
        await table.StartAsync();
        var first = table.ConcedeAsync(table.Seats[2].Id);
        await table.SubmitAsync(new PassPriorityCommand { PlayerId = table.Alice.Id }).WaitAsync(HangGuard.Bound);
        await first.WaitAsync(HangGuard.Bound);
        Assert.False(finishedInside);
        await duplicate!.WaitAsync(HangGuard.Bound);
        Assert.True(table.ConcedeAsync(table.Seats[2].Id).IsCompletedSuccessfully);
        Assert.True(table.BobAgent().HasPending);
        Assert.Single(table.Game.Departures);
        Assert.Single(Inputs(table));
        Assert.Equal(2, table.Log.Count);
        await table.SubmitAsync(new PassPriorityCommand { PlayerId = table.Bob.Id });
    }

    [Fact]
    public async Task ExternalLossAndConcessionWakeTheSurvivorAndReplayTheTerminalPrefix()
    {
        using var table = Table();
        var onFlow = new List<bool>();
        table.EventBus.Subscribe<PlayerLostEvent>(_ => onFlow.Add(table.IsOnEngineFlow));
        await table.StartFullGameAsync(rng: new GameRandom(Seed));
        table.Seats[2].MarkLost();
        Assert.False(table.Seats[2].HasLost);
        await table.ConcedeAsync(table.Bob.Id).WaitAsync(HangGuard.Bound);
        var result = await table.FullGameTask!.WaitAsync(HangGuard.Bound);
        Assert.Same(table.Alice, result.Winner);
        Assert.Equal([true, true], onFlow);
        Assert.All(table.Seats, p => Assert.True(table.RemoteAgentOf(p.Id).IsClosed));
        Assert.Equal([LeaveReason.Lost, LeaveReason.Conceded], Inputs(table).Select(i => i.Reason));
        Assert.Equal([0, 1], Inputs(table).Select(i => i.Order));
        var saved = Save(table);
        Assert.Equal(2, saved.Log.Count);
        using var copy = await GameFacade.FromSnapshot(saved, Table).WaitAsync(HangGuard.Bound);
        Assert.True(copy.FullGameTask!.IsCompletedSuccessfully);
        Assert.Equal(Position(table), Position(copy));
        Assert.Equal(Inputs(table), Inputs(copy));
        var extra = saved with { Log = [.. saved.Log, new(DateTime.UnixEpoch,
            new PassPriorityCommand { PlayerId = table.Alice.Id })] };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GameFacade.FromSnapshot(extra, Table).WaitAsync(HangGuard.Bound));
        Assert.Contains("command 3", error.Message);
    }

    [Fact]
    public async Task MultipleLossesBetweenAnswersAndTrailingMarkerResumeAtTheRealPrompt()
    {
        static GameFacade Four() => GameFacade.Create(FacadeSeats.Table(4));
        using var scope = DeterministicIdScope.Push(new DeterministicIdSource(Seed));
        using var table = Four();
        await table.StartFullGameAsync(rng: new GameRandom(Seed));
        for (var i = 0; i < 4; i++) await Keep(table, i);
        var left = table.ConcedeAsync(table.Seats[2].Id);
        table.Seats[3].MarkLost();
        await table.SubmitAsync(new PassPriorityCommand { PlayerId = table.Alice.Id }).WaitAsync(HangGuard.Bound);
        await left.WaitAsync(HangGuard.Bound);
        Assert.Equal([2, 3], Inputs(table).Select(i => i.Seat));
        Assert.True(table.BobAgent().HasPending);
        var saved = Save(table);
        Assert.IsType<LoggedDeparture>(saved.Log[^1].Command);
        using var snapshot = await GameFacade.FromSnapshot(saved, Four).WaitAsync(HangGuard.Bound);
        using var replica = await GameFacade.Rehydrate(Four, Seed, saved.Log, saved.EngineBuildId).WaitAsync(HangGuard.Bound);
        foreach (var restored in new[] { snapshot, replica })
        {
            Assert.True(restored.BobAgent().HasPending);
            Assert.Equal(Position(table), Position(restored));
            Assert.Equal(Inputs(table), Inputs(restored));
            await restored.SubmitAsync(new PassPriorityCommand { PlayerId = restored.Bob.Id });
            await restored.ConcedeAsync(restored.Bob.Id).WaitAsync(HangGuard.Bound);
        }
        await table.SubmitAsync(new PassPriorityCommand { PlayerId = table.Bob.Id });
        await table.ConcedeAsync(table.Bob.Id).WaitAsync(HangGuard.Bound);
        using var final = await GameFacade.FromSnapshot(Save(table), Four).WaitAsync(HangGuard.Bound);
        Assert.Equal(Position(table), Position(final));
        Assert.Equal(Inputs(table), Inputs(final));
    }

    [Fact]
    public async Task LeavingAtOwnWaitDoesNotExposeTheObsoletePromptOnReplay()
    {
        using var table = Table();
        await table.StartFullGameAsync(rng: new GameRandom(Seed));
        await Keep(table, 0);
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = table.SubscribePrompts(_ => next.TrySetResult());
        await table.ConcedeAsync(table.Bob.Id).WaitAsync(HangGuard.Bound);
        await next.Task.WaitAsync(HangGuard.Bound);
        Assert.Equal(DeparturePhase.Attempt, Assert.Single(Inputs(table)).Point.Phase);
        var seen = new List<Guid>();
        using var copy = await GameFacade.FromSnapshot(Save(table), Table,
            f => f.SubscribePrompts(p => seen.Add(p.PlayerId))).WaitAsync(HangGuard.Bound);
        Assert.Equal([copy.Alice.Id, copy.Seats[2].Id], seen);
        Assert.Equal(Position(table), Position(copy));
        await table.ConcedeAsync(table.Alice.Id).WaitAsync(HangGuard.Bound);
        await copy.ConcedeAsync(copy.Alice.Id).WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task InterruptedEntryIsReplayedBeforeShowingItsReplacement()
    {
        static LiveTable Build() => LiveTable.Create(
            new Seat(Hand: ["Plague Engineer"], Battlefield: ["Swamp", "Swamp", "Swamp"]),
            new Seat(), new Seat());
        var table = Build();
        GameSnapshot? replacement = null;
        Task? left = null;
        table.CancelPrompt = p =>
        {
            if (p.ChoiceOptions?.Any(o => o.Label == "Elf") != true) return false;
            if (left is null)
            {
                left = table.Facade.ConcedeAsync(table.Carol.Id);
                return true;
            }
            replacement = Save(table.Facade);
            return false;
        };
        table.PreferNames.Add("Elf");
        await table.RunAsync(table.InMain(() => LiveTable.Cast(table.In(table.Alice, ZoneType.Hand, "Plague Engineer"))));
        Assert.Empty(table.Problems);
        Assert.NotNull(replacement);
        var questions = 0;
        using var copy = await GameFacade.FromSnapshot(replacement, () => Build().Facade,
            f => f.SubscribePrompts(p => { if (p.ChoiceOptions?.Any(o => o.Label == "Elf") == true) questions++; }))
            .WaitAsync(HangGuard.Bound);
        Assert.Equal(1, questions);
        Assert.True(copy.AliceAgent().HasPending);
        Assert.Equal(DepartureBoundary.Entry, Assert.Single(Inputs(copy)).Point.Boundary);
        await copy.ConcedeAsync(copy.Bob.Id).WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task BotOnlyGameReplaysExternalCallbackLossThroughANaturalWin()
    {
        static GameFacade Bots()
        {
            var f = GameFacade.Create(FacadeSeats.Table(3, deckSize: 10));
            foreach (var seat in f.Seats) f.ReplaceAgent(seat.Id, new DeterministicBotAgent());
            return f;
        }
        using var table = Bots();
        using var sub = table.Subscribe(e =>
        {
            if (e.Type == nameof(TurnStartedEvent)) table.Seats[2].MarkLost();
        });
        await table.StartFullGameAsync(rng: new GameRandom(Seed)).WaitAsync(HangGuard.Bound);
        Assert.NotNull((await table.FullGameTask!).Winner);
        Assert.Equal(LeaveReason.Lost, Assert.Single(Inputs(table)).Reason);
        var saved = Save(table);
        Assert.Single(saved.Log);
        using var copy = await GameFacade.FromSnapshot(saved, Bots).WaitAsync(HangGuard.Bound);
        Assert.Equal(Position(table), Position(copy));
        Assert.Equal(Inputs(table), Inputs(copy));
    }

    [Fact]
    public async Task ADriverOwnsOnlyItsGameAndEngineLossesStaySynchronous()
    {
        using var other = Table();
        using var table = Table();
        await other.StartAsync();
        var agents = table.Seats.ToDictionary(p => p, _ => (IPlayerAgent)new DeterministicBotAgent());
        var driver = table.Game.Drive(agents, new GameRandom(Seed));
        using (driver.Open())
        {
            table.Bob.MarkLost();
            Assert.True(table.Bob.HasLost);
            Assert.Empty(table.Log.Actions);
            other.Seats[2].MarkLost();
            Assert.False(other.Seats[2].HasLost);
        }
        await other.SubmitAsync(new PassPriorityCommand { PlayerId = other.Alice.Id });
        Assert.Equal(LeaveReason.Lost, Assert.Single(Inputs(other)).Reason);
        await other.ConcedeAsync(other.Bob.Id).WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task StartingDuringIdlePublicationWaitsForTheEntireDrain()
    {
        using var table = Table();
        Task? start = null;
        bool? pendingInside = null;
        table.EventBus.Subscribe<PlayerLostEvent>(e =>
        {
            if (e.Player != table.Seats[2]) return;
            start = table.StartFullGameAsync(rng: new GameRandom(Seed));
            pendingInside = table.AliceAgent().HasPending;
        });
        await table.ConcedeAsync(table.Seats[2].Id).WaitAsync(HangGuard.Bound);
        await start!.WaitAsync(HangGuard.Bound);
        Assert.False(pendingInside);
        Assert.True(table.AliceAgent().HasPending);
        await table.ConcedeAsync(table.Bob.Id).WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task SettlementIncludesOffFlowLossBeforeFixationAndIgnoresLateInput()
    {
        static GameFacade Bots()
        {
            var game = Table();
            foreach (var seat in game.Seats) game.ReplaceAgent(seat.Id, new DeterministicBotAgent());
            return game;
        }
        using var table = Bots();
        table.BeforeGameResultForTest = () => EngineFlow.RunExternal(() => table.Bob.MarkLost());
        table.AfterGameResultForTest = () => EngineFlow.RunExternal(() => table.Alice.MarkLost());
        await table.StartFullGameAsync(rng: new GameRandom(Seed));
        var result = await table.FullGameTask!.WaitAsync(HangGuard.Bound);
        Assert.Equal(DepartureBoundary.Settlement, Assert.Single(Inputs(table)).Point.Boundary);
        Assert.Same(table.Bob, Assert.Single(result.Standing.Rows, r => r.Left is not null).Player);
        Assert.False(table.Alice.HasLost);
        using var copy = await GameFacade.FromSnapshot(Save(table), Bots).WaitAsync(HangGuard.Bound);
        Assert.Equal(Position(table), Position(copy));
    }

    [Fact]
    public async Task InterruptedCorrectionReplaysWithoutOfferingTheObsoleteDivision()
    {
        static LiveTable Build() => LiveTable.Create(
            new Seat(Hand: ["Arc Lightning"], Battlefield: ["Mountain", "Mountain", "Mountain"]),
            new Seat(), new Seat());
        var table = Build();
        var spell = table.In(table.Alice, ZoneType.Hand, "Arc Lightning");
        table.TargetAnswer = _ => new ChooseTargetsCommand([table.Alice.Id, table.Bob.Id]);
        table.DivisionAnswer = p => new ChooseDamageDivisionCommand(p.DamageDivisionView!.Targets
            .Select((target, i) => new DamageDivisionAllocationDto(target.TargetId, i == 0 ? 0 : 3)).ToArray());
        Task? left = null;
        table.CancelPrompt = p =>
        {
            if (p.DamageDivisionView is null || p.Label?.Contains("Confirm or correct") != true) return false;
            left = table.Facade.ConcedeAsync(table.Alice.Id);
            return true;
        };
        await table.RunAsync(table.InMain(() => LiveTable.Cast(spell)));
        Assert.NotNull(left);
        await left.WaitAsync(HangGuard.Bound);
        var saved = Save(table.Facade);
        var marker = Assert.Single(Inputs(table.Facade));
        Assert.Equal(DeparturePhase.Correction, marker.Point.Phase);
        var prefix = saved with { Log = saved.Log.TakeWhile(a => a.Command is not LoggedDeparture)
            .Append(saved.Log.First(a => a.Command is LoggedDeparture)).ToArray() };
        var reviews = 0;
        using var copy = await GameFacade.FromSnapshot(prefix, () => Build().Facade,
            f => f.SubscribePrompts(p => { if (p.Label?.Contains("Confirm or correct") == true) reviews++; }))
            .WaitAsync(HangGuard.Bound);
        Assert.Equal(0, reviews);
        Assert.Equal(marker, Assert.Single(Inputs(copy)));
        await copy.ConcedeAsync(copy.Bob.Id).WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task TwoIdleMarkersCanEndTheGameBeforeTheShuffle()
    {
        using var table = Table();
        await table.ConcedeAsync(table.Seats[2].Id);
        await table.ConcedeAsync(table.Bob.Id);
        var saved = Save(table);
        Assert.Equal(2, saved.Log.Count);
        using var copy = await GameFacade.FromSnapshot(saved, Table).WaitAsync(HangGuard.Bound);
        Assert.Equal(Position(table), Position(copy));
        Assert.Equal(Inputs(table), Inputs(copy));
        Assert.Same(copy.Alice, (await copy.FullGameTask!).Winner);
    }

    [Fact]
    public async Task IdleLossesAreSerializedAndReplayBeforeTheFirstOffer()
    {
        using var table = Table();
        table.Seats[2].MarkLost();
        await table.StartFullGameAsync(rng: new GameRandom(Seed));
        Assert.Equal(DepartureBoundary.PreStart, Assert.Single(Inputs(table)).Point.Boundary);
        using var copy = await GameFacade.FromSnapshot(Save(table), Table).WaitAsync(HangGuard.Bound);
        Assert.Equal(Position(table), Position(copy));
        await table.ConcedeAsync(table.Bob.Id).WaitAsync(HangGuard.Bound);
        await copy.ConcedeAsync(copy.Bob.Id).WaitAsync(HangGuard.Bound);
    }

    [Theory]
    [InlineData("seat")]
    [InlineData("ordinal")]
    [InlineData("order")]
    [InlineData("command")]
    public async Task DivergenceFailsWithItsInputIndex(string bad)
    {
        using var table = Table();
        await table.StartFullGameAsync(rng: new GameRandom(Seed));
        var saved = Save(table);
        var input = new DepartureInput(bad == "seat" ? 7 : 1, LeaveReason.Conceded,
            new(bad == "ordinal" ? 918 : 1, DepartureBoundary.PreStart), bad == "order" ? 1 : 0);
        GameCommand command = bad == "command" ? new MulliganCommand(true) { PlayerId = table.Bob.Id }
            : new LoggedDeparture(input);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GameFacade.FromSnapshot(saved with { Log = [new(DateTime.UnixEpoch, command)] }, Table)
                .WaitAsync(HangGuard.Bound));
        Assert.Contains("command 1", error.Message);
        await Task.WhenAll(table.ConcedeAsync(table.Bob.Id), table.ConcedeAsync(table.Seats[2].Id)).WaitAsync(HangGuard.Bound);
    }
}
