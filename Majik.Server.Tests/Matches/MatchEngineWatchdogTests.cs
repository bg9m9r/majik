using FluentAssertions;
using Majik.Server.Matches;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Majik.Server.Tests.Matches;

/// <summary>
/// The watchdog on a clock the test moves (#4269, #5136): nothing here waits
/// for time to pass or asserts how long something took.
/// </summary>
public class MatchEngineWatchdogTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan AlmostTimeout = Timeout - TimeSpan.FromTicks(1);

    // Only a hang reaches this: no assertion here is about how long it takes.
    private static readonly TimeSpan Hang = TimeSpan.FromMinutes(5);

    private readonly FakeTimeProvider _time = new();
    private readonly CaptureLogger<MatchEngineWatchdog> _logger = new();
    private readonly List<Task> _timers = new();
    private readonly MatchEngineWatchdog _watchdog;
    private readonly Guid _matchId = Guid.NewGuid();
    private int _firings;

    public MatchEngineWatchdogTests()
    {
        _watchdog = new MatchEngineWatchdog(_logger, Timeout, _time)
        {
            TimerStartedForTest = run => { lock (_timers) _timers.Add(run); },
        };
    }

    /// <summary>Captures logged entries so a test can assert a faulted
    /// onWedged callback was observed + structured-logged rather than
    /// escaping as an UnobservedTaskException.</summary>
    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Ex)> Entries { get; } = new();
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries) Entries.Add((logLevel, exception));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    private void Arm() => _watchdog.Arm(_matchId, () =>
    {
        Interlocked.Increment(ref _firings);
        return Task.CompletedTask;
    });

    /// <summary>Move the clock past every timeout, let every timer finish, and
    /// say how often the watchdog fired.</summary>
    private async Task<int> FiringsOnceAllIsQuiet()
    {
        _time.Advance(Timeout * 2);
        Task[] timers;
        lock (_timers) timers = _timers.ToArray();
        await Task.WhenAll(timers).WaitAsync(Hang);
        return Volatile.Read(ref _firings);
    }

    [Fact]
    public async Task Arm_NeverBumped_FiresOnce()
    {
        Arm();

        (await FiringsOnceAllIsQuiet()).Should().Be(1);
    }

    [Fact]
    public async Task Arm_RepeatedBumpThenStop_FiresOnceAfterFinalBump()
    {
        Arm();
        for (var i = 0; i < 5; i++)
        {
            _time.Advance(AlmostTimeout);
            _watchdog.Bump(_matchId);
        }
        _time.Advance(AlmostTimeout);
        _timers[^1].IsCompleted.Should().BeFalse("each bump starts the timeout again");
        _firings.Should().Be(0);

        (await FiringsOnceAllIsQuiet()).Should().Be(1);
    }

    [Fact]
    public async Task Cancel_BeforeElapse_NeverFires()
    {
        Arm();
        _time.Advance(AlmostTimeout);
        _watchdog.Cancel(_matchId);

        (await FiringsOnceAllIsQuiet()).Should().Be(0, "a cancelled watchdog must never fire");
    }

    [Fact]
    public void BumpAndCancel_OnUnarmedMatch_AreNoOp()
    {
        var bump = () => _watchdog.Bump(_matchId);
        var cancel = () => _watchdog.Cancel(_matchId);

        bump.Should().NotThrow();
        cancel.Should().NotThrow();
        _timers.Should().BeEmpty();
    }

    [Fact]
    public async Task Arm_CallbackThrows_IsObservedAndLoggedAtError()
    {
        _watchdog.Arm(_matchId, () => throw new InvalidOperationException("boom in watchdog callback"));

        await FiringsOnceAllIsQuiet();

        _logger.Entries.Should().Contain(e =>
            e.Level == LogLevel.Error && e.Ex is InvalidOperationException,
            "a faulted onWedged callback must be observed + logged at Error");
    }

    [Fact]
    public async Task ATimerThatFiresWhileABumpReplacesIt_IsNotArmedAgain()
    {
        // #4269 — Bump reads the armed timer, that timer fires, and only then
        // does Bump replace it: it must find the match no longer armed.
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _watchdog.Arm(_matchId, () =>
        {
            Interlocked.Increment(ref _firings);
            fired.TrySetResult();
            return Task.CompletedTask;
        });
        _watchdog.BumpReadTheTimerForTest = () =>
        {
            _time.Advance(Timeout);
            fired.Task.Wait(Hang);
        };

        _watchdog.Bump(_matchId);

        (await FiringsOnceAllIsQuiet()).Should().Be(1, "the callback is invoked exactly once");
    }

    [Fact]
    public async Task ACancelWhileABumpReplacesTheTimer_LeavesTheMatchUnarmed()
    {
        Arm();
        _watchdog.BumpReadTheTimerForTest = () => _watchdog.Cancel(_matchId);

        _watchdog.Bump(_matchId);

        (await FiringsOnceAllIsQuiet()).Should().Be(0, "a Bump must not arm a cancelled match again");
    }

    [Fact]
    public async Task ATimerReplacedByABump_AsItsDelayEnds_DoesNotFire()
    {
        // The timeouts end while other threads bump (#3581, #4269). Only the
        // armed timer may fire, and after it has the match is no longer armed:
        // one firing per Arm, whichever way the threads meet.
        for (var round = 0; round < 200; round++)
        {
            Interlocked.Exchange(ref _firings, 0);
            Arm();

            await Task.WhenAll(
                Task.Run(() => { for (var i = 0; i < 100; i++) _watchdog.Bump(_matchId); }),
                Task.Run(() => { for (var i = 0; i < 100; i++) _watchdog.Bump(_matchId); }),
                Task.Run(() => { for (var i = 0; i < 10; i++) _time.Advance(Timeout); }));

            (await FiringsOnceAllIsQuiet()).Should().Be(1, "round {0}", round);
        }
    }

    /// <summary>
    /// The Cancel-disposes-cts-before-the-timer-reads-its-token race: Bumps on
    /// every engine event can interleave, and a disposed cts only means a newer
    /// timer is already armed. In production it stormed the error log.
    /// </summary>
    [Fact]
    public async Task Bump_HammeredConcurrently_LogsNothing_AndFiresOnce()
    {
        Arm();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 4000; i++) _watchdog.Bump(_matchId);
        })));

        _firings.Should().Be(0, "no time has passed");
        (await FiringsOnceAllIsQuiet()).Should().Be(1, "one timer is armed after the bumps");
        _logger.Entries.Should().BeEmpty();
    }
}
