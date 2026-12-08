using Microsoft.Extensions.Logging;

namespace Majik.Server.Matches;

/// <summary>Per-match no-progress watchdog. <see cref="Arm"/> begins tracking a
/// match and schedules a timer; if the timeout elapses without an intervening
/// <see cref="Bump"/> or <see cref="Cancel"/>, the supplied <c>onWedged</c>
/// callback is invoked exactly once (the match is considered hung). Every engine
/// event during autonomous progression is expected to <see cref="Bump"/> the
/// timer (= progress), so the callback fires only when the loop makes no
/// progress for the configured window. The watchdog is a dumb timer — it knows
/// nothing about facades; the bridge (W5) supplies the classify-and-report
/// closure. The timers are <see cref="MatchTimers"/>'s.</summary>
public sealed class MatchEngineWatchdog
{
    private readonly ILogger<MatchEngineWatchdog> _logger;
    private readonly TimeSpan _noProgress;
    private readonly MatchTimers _timers;

    /// <summary>Production constructor. W7 binds <paramref name="noProgressSeconds"/>
    /// from config (default 90).</summary>
    public MatchEngineWatchdog(
        ILogger<MatchEngineWatchdog> logger, int noProgressSeconds = 90, TimeProvider? time = null)
        : this(logger, TimeSpan.FromSeconds(noProgressSeconds), time)
    {
    }

    /// <summary>Internal overload taking the delay directly, without
    /// whole-second granularity.</summary>
    internal MatchEngineWatchdog(
        ILogger<MatchEngineWatchdog> logger, TimeSpan noProgress, TimeProvider? time = null)
    {
        _logger = logger;
        _noProgress = noProgress;
        _timers = new MatchTimers(time);
    }

    /// <inheritdoc cref="MatchTimers.StartedForTest"/>
    internal Action<Task>? TimerStartedForTest { set => _timers.StartedForTest = value; }

    /// <summary>Test seam: runs inside <see cref="Bump"/> once it has read the
    /// armed timer, before it replaces it (#4269).</summary>
    internal Action? BumpReadTheTimerForTest { set => _timers.ReadForTest = value; }

    /// <summary>Visible for tests — the configured no-progress timeout, so the
    /// W7 DI binding of <c>Watchdog:NoProgressSeconds</c> can be asserted.</summary>
    internal TimeSpan NoProgressTimeout => _noProgress;

    /// <summary>Begin tracking <paramref name="matchId"/> and schedule the timer.
    /// If the timeout elapses with no <see cref="Bump"/>/<see cref="Cancel"/>,
    /// <paramref name="onWedged"/> is invoked exactly once. Arming an
    /// already-armed match replaces the prior timer (cancel old, start new).</summary>
    public void Arm(Guid matchId, Func<Task> onWedged) =>
        _timers.Set(
            matchId,
            _noProgress,
            onWedged,
            // The classify-and-report callback threw.
            ex => _logger.LogError(ex,
                "Match engine watchdog callback faulted. MatchId={MatchId}",
                matchId));

    /// <summary>Reset the timer: cancel the pending delay and re-arm with the
    /// same callback and same delay. No-op if the match isn't currently armed.</summary>
    public void Bump(Guid matchId) => _timers.Restart(matchId);

    /// <summary>Stop tracking + cancel the pending timer. Idempotent.</summary>
    public void Cancel(Guid matchId) => _timers.Cancel(matchId);
}
