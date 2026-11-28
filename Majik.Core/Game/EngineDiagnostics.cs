namespace Majik.Core.Game;

/// <summary>
/// Engine-side channel for a contained fault: something the rules engine
/// could not do correctly but survived (for example an effect that needs the
/// stack and has none). The facade forwards it to its contained-fault sink,
/// which test harnesses fail on and hosts log; with no subscriber it goes to
/// <see cref="System.Diagnostics.Trace"/>. Never throws.
/// </summary>
public static class EngineDiagnostics
{
    /// <summary>Raised for each report: the fault and where it happened.</summary>
    public static event Action<Exception, string>? Reported;

    public static void Report(Exception ex, string context)
    {
        ArgumentNullException.ThrowIfNull(ex);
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
