using Majik.Core.Cards;

namespace Majik.Core.Abilities;

/// <summary>
/// What a <see cref="KeywordAbility"/> marker stands for. Since #3839 every
/// card carries a marker for each keyword it prints (CR 702), bound from the
/// card data. A marker does not claim behaviour on its own: a keyword works
/// only when an engine reader enforces it from the marker
/// (<see cref="IsReadFromMarker"/>), or something builds its ability (a
/// factory, or the binder's own triggered ability for prowess, undying and
/// evoke). A marker that is neither is a label.
/// <para>
/// A reader that models only part of a keyword (rebound's exile without its
/// upkeep recast) must not act on a marker the binder added from the card
/// data: it reads <see cref="HasFactoryMarker"/>, so only a card whose factory
/// chose that partial behaviour gets it.
/// </para>
/// </summary>
public static class KeywordMarkers
{
    /// <summary>
    /// Keywords an engine reader enforces from the marker alone, for any card:
    /// combat (CR 702.2-702.19, 702.28-702.31, 702.36, 702.13, 702.14,
    /// 702.118, 702.90, 702.164), targeting (CR 702.11, 702.18), timing
    /// (CR 702.8), cost payment (CR 702.51 convoke, 702.66 delve, 702.126
    /// improvise) and the "has a kicker ability" query (CR 702.33).
    /// </summary>
    private static readonly HashSet<string> ReadFromMarker = new(StringComparer.OrdinalIgnoreCase)
    {
        "Flying", "Reach", "Trample", "Deathtouch", "Vigilance", "Haste", "Lifelink",
        "Indestructible", "Menace", "Defender", "First strike", "Double strike", "Banding", "Flanking",
        "Shadow", "Horsemanship", "Fear", "Intimidate", "Skulk",
        "Plainswalk", "Islandwalk", "Swampwalk", "Mountainwalk", "Forestwalk", "Desertwalk",
        "Wither", "Infect", "Toxic",
        "Hexproof", "Shroud", "Flash",
        "Convoke", "Delve", "Improvise",
        "Kicker", "Multikicker",
    };

    /// <summary>Keywords whose triggered ability the keyword binder builds
    /// for a creature (CR 702.108 prowess, 702.93 undying, 702.74b evoke).</summary>
    private static readonly HashSet<string> TriggerBuiltByBinder = new(StringComparer.OrdinalIgnoreCase)
    {
        "Prowess", "Undying", "Evoke",
    };

    /// <summary>True when an engine reader enforces <paramref name="keyword"/>
    /// from its marker on any card. "Hexproof from [quality]" counts
    /// (CR 702.11d-e).</summary>
    public static bool IsReadFromMarker(string keyword) =>
        ReadFromMarker.Contains(keyword)
        || keyword.StartsWith("Hexproof from ", StringComparison.OrdinalIgnoreCase);

    /// <summary>The keywords the binder builds a triggered ability for.</summary>
    public static bool IsBuiltByBinder(string keyword) => TriggerBuiltByBinder.Contains(keyword);

    /// <summary>The keywords that work from their marker on any card.</summary>
    public static IReadOnlyCollection<string> ReadFromMarkerKeywords => ReadFromMarker;

    /// <summary>
    /// True when <paramref name="marker"/> on <paramref name="card"/> is only a
    /// label: the binder added it from the card data, no reader enforces the
    /// keyword from a marker, and the card has no triggered ability built for
    /// that keyword. A factory's own marker is never a label: the factory
    /// that typed it is taken to wire the keyword.
    /// </summary>
    public static bool IsLabelOnly(ICard card, KeywordAbility marker)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(marker);
        if (!marker.FromCardData) return false;
        if (IsReadFromMarker(marker.Keyword)) return false;
        return !card.Abilities.Any(a => IsBuiltFor(a, marker.Keyword));
    }

    /// <summary>
    /// True when <paramref name="ability"/> is the built ability of
    /// <paramref name="keyword"/>: a triggered ability tagged with it
    /// (prowess, undying, evoke, storm, mobilize), or another ability object
    /// that names itself after it ("Affinity for artifacts").
    /// </summary>
    private static bool IsBuiltFor(object ability, string keyword) => ability switch
    {
        KeywordAbility => false,
        TriggeredAbility t => string.Equals(t.KeywordName, keyword, StringComparison.OrdinalIgnoreCase),
        IStaticAbility s => NamesItself(s.Description, keyword),
        Majik.Core.Costs.CostReductionAbility c => NamesItself(c.Description, keyword),
        _ => false,
    };

    private static bool NamesItself(string? description, string keyword) =>
        description is { } d && d.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)
        && (d.Length == keyword.Length || !char.IsLetter(d[keyword.Length]));

    /// <summary>
    /// True when <paramref name="card"/> carries a <paramref name="keyword"/>
    /// marker that a factory typed (not one bound from the card data). For a
    /// reader that models only part of the keyword.
    /// </summary>
    public static bool HasFactoryMarker(ICard card, string keyword)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Abilities.OfType<KeywordAbility>().Any(k =>
            !k.FromCardData && string.Equals(k.Keyword, keyword, StringComparison.OrdinalIgnoreCase));
    }
}
