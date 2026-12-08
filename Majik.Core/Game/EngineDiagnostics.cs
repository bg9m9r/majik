namespace Majik.Core.Game;

/// <summary>
/// Engine-side channel for a contained fault: something the rules engine
/// could not do correctly but survived (for example an effect that needs the
/// stack and has none). A report reaches the collectors of the flow it was
/// made on (<see cref="Collect"/>) and the process-wide
/// <see cref="Reported"/>, which the facade forwards to its host's sink; with
/// no subscriber there it goes to <see cref="System.Diagnostics.Trace"/>.
/// Never throws.
/// </summary>
public static class EngineDiagnostics
{
    private static readonly AsyncLocal<FaultCollector?> Collecting = new();

    /// <summary>Raised for each report of every game in the process: a host's
    /// channel. Whoever wants the faults of its own games, a test above all,
    /// uses <see cref="Collect"/>: a subscriber here also sees the games other
    /// callers run at the same time.</summary>
    public static event Action<Exception, string>? Reported;

    /// <summary>
    /// Collect the faults of the calling async flow until the collector is
    /// disposed: those the caller raises itself and those of every game it
    /// starts from now on, whose tasks inherit the flow. A game another flow
    /// runs is never in it. Open it before the game starts: a task that was
    /// already running does not inherit it. Collectors nest; each open one
    /// gets the fault.
    /// </summary>
    public static FaultCollector Collect()
    {
        var collector = new FaultCollector(Collecting.Value);
        Collecting.Value = collector;
        return collector;
    }

    /// <summary>Make <paramref name="collector"/>'s outer collector the
    /// flow's again, if it is the innermost one here.</summary>
    internal static void Close(FaultCollector collector)
    {
        if (ReferenceEquals(Collecting.Value, collector)) Collecting.Value = collector.Outer;
    }

    /// <summary>The key under which <see cref="WithOrigin"/> stores where a
    /// fault that was never thrown was raised.</summary>
    public const string OriginKey = "Majik.Origin";

    /// <summary>Attach <paramref name="origin"/> (a <c>new StackTrace()</c>
    /// taken where the fault was found) to an exception that is reported
    /// without being thrown, so a reader of the fault can name its frame.</summary>
    public static Exception WithOrigin(Exception ex, System.Diagnostics.StackTrace origin)
    {
        ArgumentNullException.ThrowIfNull(ex);
        ex.Data[OriginKey] = origin;
        return ex;
    }

    /// <summary>Where <paramref name="ex"/> was raised: the attached origin of
    /// a fault reported without a throw, else the exception's own trace.</summary>
    public static System.Diagnostics.StackTrace Origin(Exception ex) =>
        ex.Data[OriginKey] as System.Diagnostics.StackTrace ?? new System.Diagnostics.StackTrace(ex, false);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, HashSet<string>> ReportedOnce = new();

    /// <summary>
    /// <see cref="Report"/>, at most once per <paramref name="scope"/> object
    /// (a card or ability instance, a player, an agent: all per game) and
    /// <paramref name="key"/>, so a faulting card does not report at every
    /// priority window.
    /// </summary>
    internal static void ReportOnce(object scope, string key, Exception ex, string context)
    {
        var seen = ReportedOnce.GetValue(scope, _ => new HashSet<string>(StringComparer.Ordinal));
        lock (seen)
        {
            if (!seen.Add(key + "|" + ex.GetType().FullName)) return;
        }
        Report(ex, context);
    }

    public static void Report(Exception ex, string context)
    {
        ArgumentNullException.ThrowIfNull(ex);
        for (var collector = Collecting.Value; collector is not null; collector = collector.Outer)
            collector.Add(new ContainedFault(ex, context));
        var handlers = Reported;
        if (handlers is null)
        {
            System.Diagnostics.Trace.TraceWarning($"Majik engine: contained fault ({context}): {ex}");
            return;
        }
        try { handlers(ex, context); }
        catch { /* an observer fault must not take the engine down */ }
    }
}
