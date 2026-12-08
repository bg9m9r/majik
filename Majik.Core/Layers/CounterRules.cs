using Majik.Core.Counters;

namespace Majik.Core.Layers;

/// <summary>
/// CR 122.1 — what a counter does to the characteristics of the object it is
/// on, by the counter's name. Pure functions of the name.
/// </summary>
internal static class CounterRules
{
    /// <summary>CR 122.1b — the keyword counters.</summary>
    private static readonly string[] KeywordCounters =
    [
        "Flying", "First strike", "Double strike", "Deathtouch", "Decayed", "Exalted", "Haste", "Hexproof",
        "Indestructible", "Lifelink", "Menace", "Reach", "Shadow", "Trample", "Vigilance",
    ];

    /// <summary>
    /// CR 122.1a — a counter named "+X/+Y" or "-X/-Y" (any signs) changes
    /// power by the first number and toughness by the second, in layer 7c
    /// (CR 613.4c).
    /// </summary>
    public static bool TryPowerToughness(CounterType kind, out int power, out int toughness)
    {
        power = toughness = 0;
        var name = kind.Name;
        var slash = name.IndexOf('/');
        return slash > 0
            && TrySigned(name.AsSpan(0, slash), out power)
            && TrySigned(name.AsSpan(slash + 1), out toughness);
    }

    /// <summary>CR 122.1b — the keyword a keyword counter gives, or null.</summary>
    public static string? Keyword(CounterType kind)
    {
        foreach (var keyword in KeywordCounters)
            if (string.Equals(keyword, kind.Name, StringComparison.OrdinalIgnoreCase)) return keyword;
        return null;
    }

    private static bool TrySigned(ReadOnlySpan<char> text, out int value)
    {
        value = 0;
        if (text.Length < 2 || text[0] is not ('+' or '-')) return false;
        if (!int.TryParse(text[1..], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var magnitude)) return false;
        value = text[0] == '-' ? -magnitude : magnitude;
        return true;
    }
}
