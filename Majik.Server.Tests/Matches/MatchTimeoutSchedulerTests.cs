using FluentAssertions;
using Majik.Server.Matches;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Majik.Server.Tests.Matches;

/// <summary>
/// The clock-expiry scheduler on a clock the test moves (#5137): nothing here
/// waits for time to pass, and each way a Schedule or Cancel can meet a timer
/// is forced through a seam.
/// </summary>
public class MatchTimeoutSchedulerTests
{
    private const long ClockMillis = 90_000;
    private static readonly TimeSpan Clock = TimeSpan.FromMilliseconds(ClockMillis);

    // Only a hang reaches this: no assertion here is about how long it takes.
    private static readonly TimeSpan Hang = TimeSpan.FromMinutes(5);

    private readonly FakeTimeProvider _time = new();
    private readonly CaptureLogger<MatchTimeoutScheduler> _logger = new();
    private readonly List<Task> _timers = new();
    private readonly List<(Guid MatchId, string Holder)> _fired = new();
    private readonly MatchTimeoutScheduler _scheduler;
    private readonly Guid _matchId = Guid.NewGuid();
    private Action<string>? _onFired;

    public MatchTimeoutSchedulerTests()
    {
        _scheduler = new MatchTimeoutScheduler((matchId, holder, _) =>
        {
            lock (_fired) _fired.Add((matchId, holder));
            _onFired?.Invoke(holder);
            return Task.CompletedTask;
        }, _logger, _time)
        {
            TimerStartedForTest = run => { lock (_timers) _timers.Add(run); },
        };
    }

    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Ex)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries) Entries.Add((logLevel, exception));
        }
    }

    private void Schedule(string holder) => _scheduler.Schedule(_matchId, holder, ClockMillis);

    /// <summary>Move the clock past every timeout, let every timer finish, and
    /// say for whom the scheduler fired.</summary>
    private async Task<IEnumerable<string>> HoldersFiredOnceAllIsQuiet()
    {
        _time.Advance(Clock * 2);
        Task[] timers;
        lock (_timers) timers = _timers.ToArray();
        await Task.WhenAll(timers).WaitAsync(Hang);
        lock (_fired) return _fired.Select(f => f.Holder).ToArray();
    }

    /// <summary>Run <paramref name="act"/> once, when the first timer's delay has
    /// ended and it has not yet claimed the match.</summary>
    private async Task AsTheFirstDelayEnds(Action act)
    {
        var done = 0;
        _scheduler.TimerElapsedForTest = () =>
        {
            if (Interlocked.Exchange(ref done, 1) == 0) act();
        };
        var first = _timers[0];
        _time.Advance(Clock);
        await first.WaitAsync(Hang);
        done.Should().Be(1, "the interleaving was forced");
    }

    [Fact]
    public async Task Schedule_FiresOnceTheRemainingTimeElapses()
    {
        Schedule("stub-alice");
        _time.Advance(Clock - TimeSpan.FromTicks(1));
        _timers[0].IsCompleted.Should().BeFalse();

        (await HoldersFiredOnceAllIsQuiet()).Should().Equal("stub-alice");
        _fired[0].MatchId.Should().Be(_matchId);
    }

    [Fact]
    public async Task Schedule_TwiceCancelsFirst()
    {
        Schedule("stub-alice");
        Schedule("stub-bob");

        (await HoldersFiredOnceAllIsQuiet()).Should().Equal("stub-bob");
    }

    [Fact]
    public async Task Cancel_StopsCallback()
    {
        Schedule("stub-alice");
        _scheduler.Cancel(_matchId);

        (await HoldersFiredOnceAllIsQuiet()).Should().BeEmpty();
    }

    [Fact]
    public async Task ATimerReplacedAsItsDelayEnds_DoesNotFire()
    {
        Schedule("stub-alice");

        await AsTheFirstDelayEnds(() => Schedule("stub-bob"));

        _fired.Should().BeEmpty("alice's timer was replaced before it claimed the match");
        (await HoldersFiredOnceAllIsQuiet()).Should().Equal("stub-bob");
    }

    [Fact]
    public async Task ATimerReplacedAsItsDelayEnds_LeavesTheNewOneCancellable()
    {
        Schedule("stub-alice");
        await AsTheFirstDelayEnds(() => Schedule("stub-bob"));

        _scheduler.Cancel(_matchId);

        (await HoldersFiredOnceAllIsQuiet()).Should().NotContain("stub-bob");
    }

    [Fact]
    public async Task ATimerCancelledAsItsDelayEnds_DoesNotFire()
    {
        Schedule("stub-alice");

        await AsTheFirstDelayEnds(() => _scheduler.Cancel(_matchId));

        (await HoldersFiredOnceAllIsQuiet()).Should().BeEmpty();
    }

    [Fact]
    public async Task AScheduleAfterATimerHasClaimedTheMatch_StartsItsOwn()
    {
        // The other order: the old timer wins, and what comes after is a new one.
        _onFired = holder => { if (holder == "stub-alice") Schedule("stub-bob"); };
        Schedule("stub-alice");

        var first = _timers[0];
        _time.Advance(Clock);
        await first.WaitAsync(Hang);

        _fired.Select(f => f.Holder).Should().Equal("stub-alice");
        (await HoldersFiredOnceAllIsQuiet()).Should().Equal("stub-alice", "stub-bob");
    }

    [Fact]
    public async Task ASchedulePublishedWhileAnotherIsReplacing_IsStoppedNotAbandoned()
    {
        var done = 0;
        _scheduler.ScheduleReadTheTimerForTest = () =>
        {
            if (Interlocked.Exchange(ref done, 1) == 0) Schedule("stub-alice");
        };
        Schedule("stub-bob");

        _scheduler.Cancel(_matchId);

        // No time moves: a timer that was overwritten and not stopped never ends.
        _timers.Should().HaveCount(2).And.OnlyContain(t => t.IsCompleted || t.Wait(TimeSpan.FromSeconds(30)));
        (await HoldersFiredOnceAllIsQuiet()).Should().BeEmpty();
    }

    [Fact]
    public async Task Schedule_CallbackThrows_IsObservedAndLoggedAtError()
    {
        _onFired = _ => throw new InvalidOperationException("boom in timeout callback");
        Schedule("stub-alice");

        await HoldersFiredOnceAllIsQuiet();

        _logger.Entries.Should().Contain(e =>
            e.Level == LogLevel.Error && e.Ex is InvalidOperationException,
            "a faulted fire-and-forget timeout callback must be observed + logged at Error");
    }
}
