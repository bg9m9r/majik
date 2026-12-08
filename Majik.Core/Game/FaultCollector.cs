namespace Majik.Core.Game;

/// <summary>One contained fault: what went wrong and where.</summary>
public sealed record ContainedFault(Exception Exception, string Context)
{
    public override string ToString() => $"{Context}: {Exception.GetType().Name}: {Exception.Message}";
}

/// <summary>
/// The contained faults of one flow's games, from
/// <see cref="EngineDiagnostics.Collect"/> until it is disposed. What it holds
/// can still be read afterwards.
/// </summary>
public sealed class FaultCollector : IDisposable
{
    private readonly List<ContainedFault> _faults = new();
    private bool _closed;

    internal FaultCollector(FaultCollector? outer) => Outer = outer;

    internal FaultCollector? Outer { get; }

    /// <summary>The faults so far, in the order they were reported.</summary>
    public IReadOnlyList<ContainedFault> Faults
    {
        get { lock (_faults) return _faults.ToArray(); }
    }

    internal void Add(ContainedFault fault)
    {
        lock (_faults)
        {
            if (!_closed) _faults.Add(fault);
        }
    }

    /// <summary>Stop collecting, also for a task that inherited this collector
    /// and is still running.</summary>
    public void Dispose()
    {
        lock (_faults) _closed = true;
        EngineDiagnostics.Close(this);
    }
}
