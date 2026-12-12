using System.Text.Json;
using Majik.Core.Api.Commands;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Simulation;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

public sealed class DepartureRecordingTests
{
    [Fact]
    public async Task DuplicateRequestsShareCompletionIncludingDuringPublication()
    {
        var table = GameFacade.Create(FacadeSeats.Table(3));
        var game = table.Game;
        var bob = table.Seats[1];
        var first = game.ConcedeWhenNextChecked(bob);
        var duplicate = game.ConcedeWhenNextChecked(bob);
        Task? during = null;
        game.Services.EventBus.Subscribe<PlayerLostEvent>(_ => during = game.ConcedeWhenNextChecked(bob));
        await game.SettleConcessionsAsync();
        await Task.WhenAll(first, duplicate).WaitAsync(HangGuard.Bound);
        Assert.Same(first, duplicate);
        Assert.Same(first, during);
        Assert.Single(game.Departures);
    }

    [Fact]
    public async Task StopAtTheLastSurvivorAndReleaseEveryWaiter()
    {
        var table = GameFacade.Create(FacadeSeats.Table(3));
        var game = table.Game;
        game.RecordDeparture = table.Log.AppendDeparture;
        var requests = new[] { 2, 0, 1 }.Select(i => game.ConcedeWhenNextChecked(table.Seats[i])).ToArray();
        await game.SettleConcessionsAsync();
        await Task.WhenAll(requests).WaitAsync(HangGuard.Bound);
        Assert.Equal([table.Seats[2], table.Seats[0]], game.Departures.Select(d => d.Player));
        Assert.Same(table.Seats[1], Assert.Single(game.PlayersInGame));
        Assert.False(game.HasPendingConcession);
        Assert.Same(table.Seats[1], game.Standing.Winner);
        Assert.Equal([2, 0], table.Log.Actions.Select(a => Assert.IsType<LoggedDeparture>(a.Command).Input.Seat));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyHostLogsUnderstandDeparturesAndNormalCommandsKeepTheirWireJson(bool web)
    {
        var options = web ? JsonSerializerOptions.Web : JsonSerializerOptions.Default;
        var table = GameFacade.Create(FacadeSeats.Table(4) with { SeatingSeed = 91 });
        var game = table.Game;
        game.RecordDeparture = table.Log.AppendDeparture;
        GameCommand pass = new PassPriorityCommand { PlayerId = table.Seats[0].Id };
        table.Log.Append(pass);
        await game.TakeUpConcessionsAsync(DepartureBoundary.StateCheck);
        var first = game.QueueDeparture(table.Seats[3], LeaveReason.Lost);
        var duplicate = game.ConcedeWhenNextChecked(table.Seats[3]);
        var second = game.ConcedeWhenNextChecked(table.Seats[1]);
        Assert.Same(first, duplicate);
        Assert.Single(table.Log.Actions);
        await game.TakeUpConcessionsAsync(DepartureBoundary.Trigger);
        await Task.WhenAll(first, second).WaitAsync(HangGuard.Bound);

        var snapshot = table.SaveSnapshot();
        var saved = JsonSerializer.Deserialize<GameSnapshot>(JsonSerializer.Serialize(snapshot, options), options)!;
        Assert.Equal(3, saved.Log.Count);
        Assert.Equal(pass, saved.Log[0].Command);
        string CommandJson<T>(T row) => JsonSerializer.SerializeToElement(row, options)
            .GetProperty(web ? "command" : "Command").GetRawText();
        Assert.Equal(JsonSerializer.Serialize(pass, options), CommandJson(saved.Log[0]));
        for (var i = 1; i <= 2; i++)
        {
            var marker = Assert.IsType<LoggedDeparture>(saved.Log[i].Command);
            Assert.Equal(i == 1 ? 3 : 1, marker.Input.Seat);
            Assert.Equal(i == 1 ? LeaveReason.Lost : LeaveReason.Conceded, marker.Input.Reason);
            Assert.Equal(new DeparturePoint(2, DepartureBoundary.Trigger), marker.Input.Point);
            Assert.Equal(i - 1, marker.Input.Order);
            var action = table.Log.Actions[i];
            Assert.Equal(marker, JsonSerializer.Deserialize<ActionLog.LoggedAction>(
                JsonSerializer.Serialize(action, options), options)!.Command);
            Assert.Throws<NotSupportedException>(() => JsonSerializer.Deserialize<GameCommand>(CommandJson(action), options));
            Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize<GameCommand>(marker, options));
        }
    }

    [Theory]
    [InlineData("""{"Command":{"$departure":null}}""")]
    [InlineData("""{"Command":{"$departure":{},"$type":"pass"}}""")]
    public void ADepartureMustBeAnObjectAndTheOnlyTag(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LoggedCommand>(json));

    [Fact]
    public async Task AHostMarkerCannotAnswerAnOpenPrompt()
    {
        using var table = GameFacade.Create(FacadeSeats.Table(2));
        await table.StartAsync().WaitAsync(HangGuard.Bound);
        var marker = new LoggedDeparture(new DepartureInput(0, LeaveReason.Conceded,
            new DeparturePoint(1, DepartureBoundary.Decision), 0)) { PlayerId = table.Seats[0].Id };
        await Assert.ThrowsAsync<InvalidOperationException>(() => table.SubmitAsync(marker).WaitAsync(HangGuard.Bound));
        Assert.True(table.AliceAgent().HasPending);
        Assert.Empty(table.Log.Actions);
        foreach (var seat in table.Seats)
            await table.SubmitAsync(new PassPriorityCommand { PlayerId = seat.Id }).WaitAsync(HangGuard.Bound);
        Assert.True(table.IsRoundComplete);
    }

    [Fact]
    public async Task AcceptFirst_RecoveryPublishesTheWholePrefixOnlyAtTheNextPrompt()
    {
        var table = GameFacade.Create(FacadeSeats.Table(3));
        var game = table.Game;
        game.RecordDeparture = table.Log.AppendDeparture;
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        table.AliceAgent().BeforeAnswerPickupForTest = () => { held.TrySetResult(); return release.Task; };
        GameSnapshot? during = null;
        table.EventBus.Subscribe<PlayerLostEvent>(_ => during = table.SaveSnapshot());
        using var faults = EngineDiagnostics.Collect();
        await table.StartAsync().WaitAsync(HangGuard.Bound);
        var pass = new PassPriorityCommand { PlayerId = table.Seats[0].Id };
        var accepted = table.SubmitAsync(pass);
        await held.Task.WaitAsync(HangGuard.Bound);
        var left = table.ConcedeAsync(table.Seats[2].Id);
        try
        {
            Assert.Equal(pass, Assert.Single(table.Log.Actions).Command);
            Assert.Empty(table.SaveSnapshot().Log);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(accepted, left).WaitAsync(HangGuard.Bound);
        Assert.Empty(during!.Log);
        Assert.All(during.State.Standing!.Rows, row => Assert.Null(row.Left));
        var next = table.SaveSnapshot();
        Assert.Equal(2, next.Log.Count);
        Assert.Equal(pass, next.Log[0].Command);
        var marker = Assert.IsType<LoggedDeparture>(next.Log[1].Command);
        Assert.Equal(2, marker.Input.Seat);
        Assert.Equal(DepartureBoundary.StateCheck, marker.Input.Point.Boundary);
        Assert.Equal("Conceded", next.State.Standing!.Rows.Single(r => r.PlayerId == table.Seats[2].Id).Left);
        Assert.True(table.BobAgent().HasPending);
        await table.SubmitAsync(new PassPriorityCommand { PlayerId = table.Seats[1].Id }).WaitAsync(HangGuard.Bound);
        Assert.True(table.IsRoundComplete);
        Assert.Equal(2, next.Log.Count);
        Assert.Equal(3, table.Log.Count);
        Assert.Empty(faults.Faults);
    }

    [Fact]
    public async Task AnAnswerRacingPromptPublicationDoesNotLeakIntoItsRecoveryBoundary()
    {
        var table = GameFacade.Create(FacadeSeats.Table(2));
        var bob = table.BobAgent();
        var publish = bob.PromptRaised!;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bob.BeforeAnswerPickupForTest = () => release.Task;
        Task? early = null;
        // Submit after the seat became answerable but before the facade built
        // its snapshot. The recovery prefix must still end at Alice's pass.
        bob.PromptRaised = (kinds, payload, accepted) =>
        {
            early = table.SubmitAsync(new PassPriorityCommand { PlayerId = bob.Player.Id });
            publish(kinds, payload, accepted);
        };
        await table.StartAsync().WaitAsync(HangGuard.Bound);
        var alice = new PassPriorityCommand { PlayerId = table.Seats[0].Id };
        await table.SubmitAsync(alice).WaitAsync(HangGuard.Bound);
        try
        {
            Assert.Equal(2, table.Log.Count);
            Assert.Equal(alice, Assert.Single(table.SaveSnapshot().Log).Command);
        }
        finally { release.TrySetResult(); }
        await early!.WaitAsync(HangGuard.Bound);
        await table.RoundTask!.WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task ReentrantLossIsQueuedInOrderAndForksInheritNeitherQueueNorRecorder()
    {
        var table = GameFacade.Create(FacadeSeats.Table(4));
        var game = table.Game;
        game.RecordDeparture = table.Log.AppendDeparture;
        var first = game.ConcedeWhenNextChecked(table.Seats[2]);
        var copy = GameStateCloner.Clone(table.Seats);
        var fork = copy.Players[0].Game!;
        Assert.False(fork.HasPendingConcession);
        var forkRequest = fork.ConcedeWhenNextChecked(copy.Players[0]);
        await fork.SettleConcessionsAsync();
        await forkRequest.WaitAsync(HangGuard.Bound);
        Assert.Empty(table.Log.Actions);
        Assert.False(first.IsCompleted);
        Assert.Empty(game.Departures);

        Task? reentered = null;
        table.EventBus.Subscribe<PlayerLostEvent>(e =>
        {
            if (e.Player == table.Seats[2]) reentered = game.ConcedeWhenNextChecked(table.Seats[1]);
        });
        await game.SettleConcessionsAsync();
        await Task.WhenAll(first, reentered!).WaitAsync(HangGuard.Bound);
        Assert.Equal([2, 1], table.Log.Actions.Select(a => Assert.IsType<LoggedDeparture>(a.Command).Input.Seat));
        Assert.Equal(2, game.Departures.Count);
        Assert.Same(copy.Players[0], Assert.Single(fork.Departures).Player);
    }

    [Fact]
    public async Task AThreeSeatForkCannotDisturbALivePromptOrReceiveLiveLosses()
    {
        var table = GameFacade.Create(FacadeSeats.Table(3));
        table.Game.RecordDeparture = table.Log.AppendDeparture;
        await table.StartAsync().WaitAsync(HangGuard.Bound);
        string Fingerprint() => StateFingerprint.Of(table.Seats, table.LiveStack, table.Triggers.PendingCount);
        var before = Fingerprint();
        var prompt = table.AliceAgent().ExpectedCommandKinds;
        var copy = GameStateCloner.Clone(table.Seats, table.LiveStack);
        var fork = copy.Players[0].Game!;
        var lost = fork.ConcedeWhenNextChecked(copy.Players[1]);
        await fork.SettleConcessionsAsync();
        await lost.WaitAsync(HangGuard.Bound);
        Assert.Equal(before, Fingerprint());
        Assert.Empty(table.Log.Actions);
        Assert.True(table.AliceAgent().HasPending);
        Assert.Same(prompt, table.AliceAgent().ExpectedCommandKinds);

        var live = table.ConcedeAsync(table.Seats[2].Id);
        await table.SubmitAsync(new PassPriorityCommand { PlayerId = table.Seats[0].Id }).WaitAsync(HangGuard.Bound);
        await live.WaitAsync(HangGuard.Bound);
        Assert.Same(table.Seats[2], Assert.Single(table.Game.Departures).Player);
        Assert.Same(copy.Players[1], Assert.Single(fork.Departures).Player);
        Assert.False(copy.Players[2].HasLost);
        await table.SubmitAsync(new PassPriorityCommand { PlayerId = table.Seats[1].Id }).WaitAsync(HangGuard.Bound);
    }

    [Fact]
    public async Task ProductionFacadeDoesNotWriteUntilReplayIsInstalled()
    {
        var table = GameFacade.Create(FacadeSeats.Table(3));
        await table.ConcedeAsync(table.Seats[1].Id).WaitAsync(HangGuard.Bound);
        Assert.Single(table.Game.Departures);
        Assert.Empty(table.SaveSnapshot().Log);
        Assert.Equal(DepartureBoundary.PreStart, table.Game.LastDeparturePoint.Boundary);
    }

    [Fact]
    public async Task EverySynchronousAttemptIncludingRetriesAndCorrectionGetsItsPointBeforeDispatch()
    {
        var table = GameFacade.Create(FacadeSeats.Table(3));
        var channel = table.Game.Services.Decisions;
        var seat = new ReviewingSeat();
        channel.Seat(table.Seats[0], seat, SeatKind.Remote);
        channel.Policy = channel.Policy with { Remote = channel.Policy.Remote with { MaxRefusals = 1 } };
        Assert.Equal(1, await channel.Ask(new ChooseNumber(table.Seats[0], new DecisionContext(DecisionReason.X))));
        Assert.Equal([
            new DeparturePoint(2, DepartureBoundary.Decision, 1, DeparturePhase.Attempt),
            new DeparturePoint(4, DepartureBoundary.Decision, 2, DeparturePhase.Attempt),
            new DeparturePoint(6, DepartureBoundary.Decision, 3, DeparturePhase.Correction)
        ], seat.Points);
    }

    private sealed class ReviewingSeat : IDecider, ICorrectionDecider
    {
        public List<DeparturePoint> Points { get; } = [];
        public void NotifyRefusal(RefusedAnswer refusal) { }

        public Task<T> Decide<T>(Decision<T> decision, CancellationToken ct)
        {
            Points.Add(decision.For.Game!.LastDeparturePoint);
            return Task.FromResult((T)(object)(-1));
        }

        public Task<T> Correct<T>(DecisionCorrection<T> correction, CancellationToken ct)
        {
            Points.Add(correction.Decision.For.Game!.LastDeparturePoint);
            return Task.FromResult((T)(object)1);
        }
    }

    [Fact]
    public async Task ALossAlreadyAppliedByTheGameConsumesNoPlaceInTheLog()
    {
        var table = GameFacade.Create(FacadeSeats.Table(4));
        var game = table.Game;
        game.RecordDeparture = table.Log.AppendDeparture;
        var first = game.ConcedeWhenNextChecked(table.Seats[0]);
        var second = game.ConcedeWhenNextChecked(table.Seats[1]);
        game.Leave(table.Seats[0], LeaveReason.Lost);
        await game.TakeUpConcessionsAsync(DepartureBoundary.Mana);
        await Task.WhenAll(first, second).WaitAsync(HangGuard.Bound);
        var marker = Assert.IsType<LoggedDeparture>(Assert.Single(table.Log.Actions).Command);
        Assert.Equal(1, marker.Input.Seat);
        Assert.Equal(0, marker.Input.Order);
        Assert.Equal(DepartureBoundary.Mana, marker.Input.Point.Boundary);
        Assert.Equal([LeaveReason.Lost, LeaveReason.Conceded], game.Departures.Select(d => d.Reason));
    }

    [Fact]
    public void EmptyCheckpointsAdvanceWithoutAllocating()
    {
        var game = GameFacade.Create(FacadeSeats.Table(3)).Game;
        void Check()
        {
            for (var i = 0; i < 10_000; i++)
            {
                game.BeginDecisionAttempt(1, DeparturePhase.Attempt);
                if (!game.TakeUpConcessionsAsync(DepartureBoundary.StateCheck).IsCompletedSuccessfully)
                    throw new InvalidOperationException("Empty drain yielded");
            }
        }
        Check();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Check();
        var delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, delta);
        Assert.Equal(60_000, game.LastDeparturePoint.Ordinal);
    }
}
