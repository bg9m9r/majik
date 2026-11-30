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
