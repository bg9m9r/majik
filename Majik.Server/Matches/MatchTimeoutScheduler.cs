using Microsoft.Extensions.Logging;

namespace Majik.Server.Matches;

/// <summary>Per-match Timer firing the timeout callback when the priority
/// holder's clock should hit 0. Calls to <see cref="Schedule"/> replace any
/// previously-scheduled timer for the same matchId; a timer that was replaced
/// or cancelled never calls back (<see cref="MatchTimers"/>). The callback
/// receives the matchId + holder sub.</summary>
public sealed class MatchTimeoutScheduler
{
    private readonly Func<Guid, string, CancellationToken, Task> _onTimeout;
    private readonly ILogger<MatchTimeoutScheduler>? _logger;
    private readonly MatchTimers _timers;

    public MatchTimeoutScheduler(
        Func<Guid, string, CancellationToken, Task> onTimeout,
        ILogger<MatchTimeoutScheduler>? logger = null,
        TimeProvider? time = null)
    {
        _onTimeout = onTimeout;
        _logger = logger;
        _timers = new MatchTimers(time);
    }

    /// <inheritdoc cref="MatchTimers.StartedForTest"/>
    internal Action<Task>? TimerStartedForTest { set => _timers.StartedForTest = value; }

    /// <inheritdoc cref="MatchTimers.ElapsedForTest"/>
    internal Action? TimerElapsedForTest { set => _timers.ElapsedForTest = value; }

    /// <inheritdoc cref="MatchTimers.ReadForTest"/>
    internal Action? ScheduleReadTheTimerForTest { set => _timers.ReadForTest = value; }

    public void Schedule(Guid matchId, string holderSub, long remainingMillis) =>
        _timers.Set(
            matchId,
            TimeSpan.FromMilliseconds(Math.Max(0, remainingMillis)),
            () => _onTimeout(matchId, holderSub, CancellationToken.None),
            // E.g. the retry policy exhausted its budget on a transient Mongo
            // fault. The match is left in Playing and will need manual /
            // cleanup-sweep recovery.
            ex => _logger?.LogError(ex,
                "Match timeout callback faulted. MatchId={MatchId} HolderSub={HolderSub}",
                matchId, holderSub));

    public void Cancel(Guid matchId) => _timers.Cancel(matchId);
}
