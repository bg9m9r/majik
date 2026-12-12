using Majik.Core.Players;

namespace Majik.Core.Game;

public sealed partial class Game
{
    // InputGate serializes the handoff from an idle drain to a driver and
    // from the driver's last drain to a fixed result (CR 104.1, 104.2a).
    private bool _running;
    private bool _fixed;
    private TaskCompletionSource? _idle;

    internal Task RequestDeparture(Player player, LeaveReason reason)
    {
        Task applied;
        TaskCompletionSource? idle = null;
        lock (InputGate)
        {
            applied = QueueDeparture(player, reason);
            if (applied.IsCompleted) return applied;
            if (!_running && _idle is null)
                idle = _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            else WakeDeparture?.Invoke();
        }
        if (idle is not null) _ = SettleIdleAsync(idle);
        return applied;
    }

    private async Task SettleIdleAsync(TaskCompletionSource owner)
    {
        using var flow = EngineFlow.Enter(this);
        var boundary = IdSource is null ? DepartureBoundary.PreStart : DepartureBoundary.Settlement;
        while (true)
        {
            try
            {
                BeginIdle?.Invoke();
                try { await TakeUpConcessionsAsync(boundary).ConfigureAwait(false); }
                finally { EndIdle?.Invoke(); }
            }
            catch (Exception error) { FailDepartures(error); }

            lock (InputGate)
            {
                if (_concessions.Count != 0) continue;
                _idle = null;
                owner.TrySetResult();
                return;
            }
        }
    }

    internal Task ReserveRun()
    {
        lock (InputGate)
        {
            if (_running) throw new InvalidOperationException("Game already running.");
            _running = true;
            return _idle?.Task ?? Task.CompletedTask;
        }
    }

    internal IDisposable EnterDriver()
    {
        // The facade owns a wider scope including result fixation. A driver
        // opened directly (also on a simulation fork) owns just its game.
        if (ReferenceEquals(EngineFlow.Current, this)) return EngineFlow.Enter(this);
        lock (InputGate)
        {
            if (_idle is not null) throw new InvalidOperationException("A departure is still settling.");
            ReserveRun();
        }
        return new DriverScope(this, EngineFlow.Enter(this));
    }

    private sealed class DriverScope(Game game, IDisposable flow) : IDisposable
    {
        public void Dispose()
        {
            flow.Dispose();
            game.ReleaseRun();
        }
    }

    internal void ReleaseRun()
    {
        TaskCompletionSource? idle = null;
        lock (InputGate)
        {
            _running = false;
            if (_concessions.Count != 0)
                idle = _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        if (idle is not null) _ = SettleIdleAsync(idle);
    }

    internal async ValueTask FixDeparturesAsync()
    {
        while (true)
        {
            DeparturePoint point;
            lock (InputGate)
            {
                point = AdvanceCheckpoint(DepartureBoundary.Settlement);
                ReplayDeparture?.Invoke(point, 0);
                if (_concessions.Count == 0)
                {
                    _fixed = true;
                    return;
                }
            }
            await DrainDeparturesAsync(point, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private void FailDepartures(Exception error)
    {
        lock (InputGate)
        {
            while (_concessions.TryDequeue(out var request))
            {
                _requested![request.Seat] = null;
                request.Applied.TrySetException(error);
            }
        }
    }

    internal bool IsRequested(int seat) => _requested?[seat] is not null;

    // The caller holds InputGate. Only the leaver's own outstanding
    // question or the last survivor's can be closed here. Entry preparation
    // already owns its interruption and retry (CR 800.4a).
    internal bool EndsWait(Player player)
    {
        if (_concessions.Count == 0) return false;
        var remaining = 0;
        for (var i = 0; i < Players.Count; i++)
        {
            if (Players[i].HasLost) continue;
            if (_requested![i] is null) remaining++;
            else if (ReferenceEquals(Players[i], player)) return true;
        }
        return remaining < 2;
    }
}
