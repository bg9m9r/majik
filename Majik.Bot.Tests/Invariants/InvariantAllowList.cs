namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// The invariant violations known today, each with the item that tracks it
/// (#4465). Shrink-only: a fix removes its entries; a violation not listed here
/// is new, and is fixed or filed, not added. Report-only for now, so neither a
/// new key nor a vanished one fails a run.
/// </summary>
public static class InvariantAllowList
{
    /// <summary>Keys the full-game gate's games produce; the gate names one that
    /// no longer occurs.</summary>
    public static readonly IReadOnlyDictionary<string, int> Gate = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["110.5|attached|Exile"] = 4498,
        ["110.5|damage|Exile"] = 4498,
        ["110.5|damage|Graveyard"] = 4498,
        ["110.5|damage|Hand"] = 4498,
        ["400.1|in-two-zones|Legion Leadership"] = 4154,
        ["400.1|in-two-zones|Suppression Ray"] = 4154,
        ["500.4|floating-mana"] = 4497,
        ["506.4|off-battlefield"] = 4499,
        ["601.2|activate|Castle Locthwain"] = 4503,
        ["601.2|activate|Dryad Arbor"] = 4503,
        ["601.2|activate|Tameshi, Reality Architect"] = 4503,
    };

    /// <summary>Keys only the longer chaos soak reaches. The gate does not
    /// expect them.</summary>
    public static readonly IReadOnlyDictionary<string, int> SoakOnly = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["110.5|attached|Graveyard"] = 4498,
        ["110.5|attached|Hand"] = 4498,
        ["110.5|attached|Stack"] = 4498,
        ["110.5|damage|Library"] = 4498,
        ["400.1|card-appeared|Avatar Roku"] = 4500,
        ["400.1|card-appeared|Reflection of Kiki-Jiki"] = 4500,
        // A creature that turns into a planeswalker in place stays in combat.
        ["506.4|not-a-creature"] = 4489,
        ["601.2|cast|Kozilek's Command"] = 4502,
        ["601.2|cast|Prismatic Ending"] = 4501,
        ["601.2|cast|Thoughtseize"] = 4501,
    };

    public static bool TryGetIssue(string key, out int issue) =>
        Gate.TryGetValue(key, out issue) || SoakOnly.TryGetValue(key, out issue);
}
