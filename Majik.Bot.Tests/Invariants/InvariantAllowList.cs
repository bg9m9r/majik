namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// The invariant violations the full-game gate's games produce today, each with
/// the item that tracks it (#4465). Shrink-only: a fix removes its entries; a
/// violation not listed here is new, and is fixed or filed, not added. The gate
/// is report-only for now, so neither a new key nor a vanished one fails it.
/// </summary>
public static class InvariantAllowList
{
    public static readonly IReadOnlyDictionary<string, int> Entries = new Dictionary<string, int>(StringComparer.Ordinal)
    {
    };
}
