using System.Collections.Concurrent;

namespace Majik.Server.Matches;

/// <summary>
/// One one-shot timer per match, behind <see cref="MatchTimeoutScheduler"/> and
/// <see cref="MatchEngineWatchdog"/>. The entry in the dictionary is the armed
/// timer, and every change to it is atomic on that entry (#4269, #5137):
/// <list type="bullet">
/// <item>a timer fires only by removing its own entry, so one that was replaced
/// or cancelled as its delay ended does nothing, and takes no other timer's
/// entry with it;</item>
/// <item>whoever takes an entry out of the dictionary (or never puts it in)
/// stops and disposes it, and no one else does.</item>
/// </list>
/// A callback that has already claimed its entry is not stopped by a later
/// <see cref="Set"/> or <see cref="Cancel"/>.
/// </summary>
internal sealed class MatchTimers(TimeProvider? time)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    /// <summary>Test seam: each timer's run, which ends once it has fired (the
    /// callback done) or been replaced or cancelled.</summary>
    internal Action<Task>? StartedForTest { get; set; }

    /// <summary>Test seam: runs once <see cref="Set"/> or <see cref="Restart"/>
    /// has read the armed timer, before it replaces it.</summary>
    internal Action? ReadForTest { get; set; }

    /// <summary>Test seam: runs when a timer's delay has ended, before it
    /// claims the match.</summary>
    internal Action? ElapsedForTest { get; set; }

    /// <summary>Arm <paramref name="matchId"/>, replacing any timer it has.
    /// <paramref name="faulted"/> observes what <paramref name="fire"/> throws.</summary>
    public void Set(Guid matchId, TimeSpan due, Func<Task> fire, Action<Exception> faulted)
    {
        var (next, delay) = NewTimer(due, fire, faulted);
        while (true)
        {
            var armed = _entries.TryGetValue(matchId, out var existing);
            ReadForTest?.Invoke();
            if (!armed)
            {
                if (_entries.TryAdd(matchId, next)) break;
            }
            else if (_entries.TryUpdate(matchId, next, existing!))
            {
                Stop(existing!);
                break;
            }
        }
        Watch(matchId, next, delay);
    }

    /// <summary>Start the armed timer's time again. No-op if there is none.</summary>
    public void Restart(Guid matchId)
    {
        if (!_entries.TryGetValue(matchId, out var existing)) return;
        ReadForTest?.Invoke();
        var (next, delay) = NewTimer(existing.Due, existing.Fire, existing.Faulted);
        // Replace that timer and no other (#4269): it may have fired or been
        // cancelled since it was read, and then the match is not armed again;
        // or someone else replaced it, and that timer is as new as ours.
        if (!_entries.TryUpdate(matchId, next, existing))
        {
            Stop(next);
            return;
        }
        Stop(existing);
        Watch(matchId, next, delay);
    }

    /// <summary>Disarm the match. Idempotent.</summary>
    public void Cancel(Guid matchId)
    {
        if (_entries.TryRemove(matchId, out var entry)) Stop(entry);
    }

    private static void Stop(Entry entry)
    {
        entry.Cts.Cancel();
        entry.Cts.Dispose();
    }

    // The delay starts here, on the caller, so the time counts from the call
    // itself; and while the cts is still private to this thread, so no racing
    // caller can have disposed it.
    private (Entry Entry, Task Delay) NewTimer(TimeSpan due, Func<Task> fire, Action<Exception> faulted)
    {
        var cts = new CancellationTokenSource();
        var delay = Task.Delay(due, _time, cts.Token);
        return (new Entry(due, fire, faulted, cts), delay);
    }

    // Only for a published entry: the timer fires by removing it.
    private void Watch(Guid matchId, Entry entry, Task delay)
    {
        var run = FireAsync(matchId, entry, delay);
        StartedForTest?.Invoke(run);
    }

    private async Task FireAsync(Guid matchId, Entry entry, Task delay)
    {
        try
        {
            // Never on the caller, even if the delay has already ended.
            await delay.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        catch (OperationCanceledException)
        {
            return; // replaced or cancelled
        }

        try
        {
            ElapsedForTest?.Invoke();
            // Remove this entry, not whatever the match has now, and before
            // firing: the callback runs once and a later call finds no timer.
            if (!_entries.TryRemove(new KeyValuePair<Guid, Entry>(matchId, entry))) return;
            entry.Cts.Dispose();
            await entry.Fire().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Observed here so it does not vanish as an UnobservedTaskException.
            entry.Faulted(ex);
        }
    }

    // A class, not a record: the dictionary compares entries by identity.
    private sealed class Entry(TimeSpan due, Func<Task> fire, Action<Exception> faulted, CancellationTokenSource cts)
    {
        public TimeSpan Due { get; } = due;
        public Func<Task> Fire { get; } = fire;
        public Action<Exception> Faulted { get; } = faulted;
        public CancellationTokenSource Cts { get; } = cts;
    }
}
