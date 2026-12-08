using System.Collections.Concurrent;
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
/// closure. Mirrors <see cref="MatchTimeoutScheduler"/>'s shape (per-match dict
/// + <see cref="CancellationTokenSource"/> + <c>Task.Delay</c> on a
/// <see cref="TimeProvider"/>, with fault logging and idempotent removal).</summary>
public sealed class MatchEngineWatchdog
{
    private readonly ILogger<MatchEngineWatchdog> _logger;
    private readonly TimeSpan _noProgress;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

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
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Test seam: each timer's run, which ends once it has fired (the
    /// callback done) or been replaced or cancelled.</summary>
    internal Action<Task>? TimerStartedForTest { get; set; }

    /// <summary>Test seam: runs inside <see cref="Bump"/> once it has read the
    /// armed timer, before it replaces it (#4269).</summary>
    internal Action? BumpReadTheTimerForTest { get; set; }

    /// <summary>Visible for tests — the configured no-progress timeout, so the
    /// W7 DI binding of <c>Watchdog:NoProgressSeconds</c> can be asserted.</summary>
    internal TimeSpan NoProgressTimeout => _noProgress;

    /// <summary>Begin tracking <paramref name="matchId"/> and schedule the timer.
    /// If the timeout elapses with no <see cref="Bump"/>/<see cref="Cancel"/>,
    /// <paramref name="onWedged"/> is invoked exactly once. Arming an
    /// already-armed match replaces the prior timer (cancel old, start new).</summary>
    public void Arm(Guid matchId, Func<Task> onWedged)
    {
        Cancel(matchId);
        Start(matchId, onWedged);
    }

    /// <summary>Reset the timer: cancel the pending delay and re-arm with the
    /// same callback and same delay. No-op if the match isn't currently armed.</summary>
    public void Bump(Guid matchId)
    {
        if (!_entries.TryGetValue(matchId, out var existing)) return;
        BumpReadTheTimerForTest?.Invoke();
        var (next, delay) = NewTimer(existing.OnWedged);
        // Replace that timer and no other (#4269): it may have fired or been
        // cancelled since it was read, and then the match is not armed again;
        // or another Bump replaced it, and that one's timer is as new as ours.
        if (!_entries.TryUpdate(matchId, next, existing))
        {
            Stop(next);
            return;
        }
        Stop(existing);
        Watch(matchId, next, delay);
    }

    /// <summary>Stop tracking + cancel the pending timer. Idempotent.</summary>
    public void Cancel(Guid matchId)
    {
        if (_entries.TryRemove(matchId, out var entry)) Stop(entry);
    }

    // By whoever took the entry out of the dictionary (or never put it in).
    private static void Stop(Entry entry)
    {
        entry.Cts.Cancel();
        entry.Cts.Dispose();
    }

    private void Start(Guid matchId, Func<Task> onWedged)
    {
        var (entry, delay) = NewTimer(onWedged);
        _entries[matchId] = entry;
        Watch(matchId, entry, delay);
    }

    // The delay starts here, on the caller, so the timeout counts from the
    // Arm or Bump itself; and while the cts is still private to this thread,
    // so no racing Bump or Cancel can have disposed it.
    private (Entry Entry, Task Delay) NewTimer(Func<Task> onWedged)
    {
        var cts = new CancellationTokenSource();
        var delay = Task.Delay(_noProgress, _time, cts.Token);
        return (new Entry(onWedged, cts), delay);
    }

    // Only for a published entry: the timer fires by removing it.
    private void Watch(Guid matchId, Entry entry, Task delay)
    {
        var run = FireAsync(matchId, entry, delay);
        TimerStartedForTest?.Invoke(run);
    }

    private async Task FireAsync(Guid matchId, Entry entry, Task delay)
    {
        try
        {
            // Never on the caller of Arm or Bump, even if the delay has ended.
            await delay.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            // Fire only if this timer is still the armed one, and remove it
            // before firing so a later Bump/Cancel is a clean no-op and the
            // callback runs exactly once. A Bump that landed as the delay
            // ended has already replaced this entry (and a Cancel removed
            // it): removing by key alone would take the newer timer's entry
            // and fire for both.
            if (!_entries.TryRemove(new KeyValuePair<Guid, Entry>(matchId, entry))) return;
            entry.Cts.Dispose();
            await entry.OnWedged().ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* expected on Bump/Cancel/Arm-replace */ }
        catch (Exception ex)
        {
            // The onWedged callback (classify-and-report) threw. Observe +
            // structured-log so it doesn't surface as an
            // UnobservedTaskException and vanish.
            _logger.LogError(ex,
                "Match engine watchdog callback faulted. MatchId={MatchId}",
                matchId);
        }
    }

    private sealed record Entry(Func<Task> OnWedged, CancellationTokenSource Cts);
}
