namespace Majik.Core.Players.Agents;

/// <summary>
/// CR 700.2 / 700.2d â€” the simplest legal multi-mode answer for a bot: the one
/// mode its single-mode scoring likes best, then the earliest other modes until
/// the minimum is met. A "one or both" / "one or more" spell therefore gets
/// exactly the pick the bot made before multi-mode prompts existed; a "choose
/// two" spell adds the first other mode.
/// </summary>
public static class BotModeChoice
{
    public static IReadOnlyList<int> FromBestMode(int best, int modeCount, int minModes)
    {
        if (modeCount <= 0) return Array.Empty<int>();
        var picked = new List<int> { Math.Clamp(best, 0, modeCount - 1) };
        var need = Math.Clamp(minModes, 1, modeCount);
        for (var i = 0; i < modeCount && picked.Count < need; i++)
        {
            if (!picked.Contains(i)) picked.Add(i);
        }
        return picked;
    }

    /// <summary>
    /// CR 601.2c / 700.2 — the indices the engine offers: the modes whose
    /// <paramref name="unavailable"/> reason is null (a chosen targeted mode
    /// needs its printed minimum of legal targets). A missing or short reasons
    /// list offers every mode.
    /// </summary>
    public static IReadOnlyList<int> Choosable(int modeCount, IReadOnlyList<string?>? unavailable)
        => Enumerable.Range(0, Math.Max(0, modeCount))
            .Where(i => unavailable is null || i >= unavailable.Count || unavailable[i] is null)
            .ToList();

    /// <summary>
    /// The pick restricted to the offered modes: <paramref name="bestAmongOffered"/>
    /// is the bot's choice over the offered modes' texts only (an index into
    /// <paramref name="offered"/>); further modes come from the offered ones
    /// until the minimum is met. Only when fewer modes are offered than the
    /// minimum does a mode the engine marked unavailable come in (the cast is
    /// then illegal whatever is picked, and the engine reverses it).
    /// </summary>
    public static IReadOnlyList<int> FromOffered(
        int bestAmongOffered, IReadOnlyList<int> offered, int modeCount, int minModes)
    {
        if (offered.Count == 0) return FromBestMode(0, modeCount, minModes);
        var picked = new List<int> { offered[Math.Clamp(bestAmongOffered, 0, offered.Count - 1)] };
        var need = Math.Clamp(minModes, 1, modeCount);
        foreach (var i in offered)
        {
            if (picked.Count >= need) break;
            if (!picked.Contains(i)) picked.Add(i);
        }
        for (var i = 0; i < modeCount && picked.Count < need; i++)
            if (!picked.Contains(i)) picked.Add(i);
        return picked;
    }
}
