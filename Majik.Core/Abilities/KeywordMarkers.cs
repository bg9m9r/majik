using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Keywords;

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
        "Indestructible", "Menace", "Defender", "First strike", "Double strike",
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
    /// keyword from a marker, the card has no ability built for that keyword,
    /// and the card definition did not build its behaviour another way
    /// (<see cref="IsBuiltByDefinition"/>). A factory's own marker is never a
    /// label: the factory that typed it is taken to wire the keyword.
    /// </summary>
    public static bool IsLabelOnly(ICard card, KeywordAbility marker)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(marker);
        if (!marker.FromCardData) return false;
        if (IsReadFromMarker(marker.Keyword)) return false;
        if (IsBuiltByDefinition(card, marker.Keyword)) return false;
        return !card.Abilities.Any(a => IsBuiltFor(a, marker.Keyword));
    }

    /// <summary>
    /// #3963 — the implemented cards whose escalate cost (CR 702.121) their
    /// spell definition charges. The definition is built per cast, so the
    /// card object carries nothing to read; a guard pins this list to the
    /// implemented cards that print escalate.
    /// </summary>
    public static readonly IReadOnlySet<string> EscalateBySpellDefinition =
        new HashSet<string>(StringComparer.Ordinal) { "Collective Brutality", "Collective Defiance" };

    /// <summary>
    /// #3963 — keywords whose behaviour the card definition builds as
    /// something other than a marker or a tagged trigger, each read where the
    /// engine acts on it:
    /// <list type="bullet">
    /// <item>Protection — a <see cref="ProtectionAbility"/> (CR 702.16;
    /// Rules/Protection).</item>
    /// <item>Equip — an <see cref="EquipActivatedAbility"/> (CR 702.6).</item>
    /// <item>Cycling and typecycling — an activated ability with a cycling
    /// <see cref="DiscardSelfCost"/>, offered from hand (CR 702.29;
    /// ActivationZone).</item>
    /// <item>Madness — <see cref="MadnessCatalog"/> (CR 702.35; the discard
    /// funnel).</item>
    /// <item>Enchant — an Aura: the attachment-legality state-based action
    /// reads its restriction (CR 702.5, 704.5m).</item>
    /// <item>Flashback, suspend, spectacle — the printed costs the cast
    /// options offer (CR 702.34, 702.62, 702.137; set when the deck card is
    /// built for a game). A flashback cost with a part the engine cannot pay
    /// is not offered, so it stays a label.</item>
    /// <item>Devoid — <c>Card.IsDevoid</c>, read by the colour rules
    /// (CR 702.114).</item>
    /// <item>Escalate — <see cref="EscalateBySpellDefinition"/>.</item>
    /// <item>Cascade, living weapon, evolve, ingest, outlast, vanishing,
    /// storm, modular, sunburst, equip, level up, ascend — a triggered or
    /// activated ability the factory built whose effect names the keyword
    /// ("level counter" for level up, "city's blessing" for ascend).</item>
    /// </list>
    /// </summary>
    public static bool IsBuiltByDefinition(ICard card, string keyword)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(keyword);
        // The factory words a protection's quality its own way ("coloured
        // spells" for "spells that are one or more colors"), so any built
        // protection ability stands for the printed protection line.
        if (keyword.StartsWith("Protection from ", StringComparison.OrdinalIgnoreCase))
            return card.Abilities.OfType<ProtectionAbility>().Any();
        if (keyword.EndsWith("cycling", StringComparison.OrdinalIgnoreCase))
            return card.Abilities.OfType<ActivatedAbility>()
                .Any(a => a.Costs.OfType<DiscardSelfCost>().Any(c => c.Cycling));
        if (keyword.StartsWith("Enchant", StringComparison.OrdinalIgnoreCase))
            return card.HasSubtype(CardSubtype.Aura);
        return keyword.ToLowerInvariant() switch
        {
            "equip" => card.Abilities.OfType<EquipActivatedAbility>().Any() || AnEffectNames(card, "equip"),
            "madness" => MadnessCatalog.HasMadness(card),
            "flashback" => card is Card { PrintedFlashback: { UnsupportedCost: null } },
            "suspend" => card is Card { PrintedSuspend: not null },
            "spectacle" => card is Card { PrintedSpectacleCost: not null },
            "devoid" => card is Card { IsDevoid: true },
            "escalate" => EscalateBySpellDefinition.Contains(card.Name),
            "cascade" or "living weapon" or "evolve" or "ingest" or "outlast" or "vanishing" or "storm"
                or "modular" or "sunburst" => AnEffectNames(card, keyword),
            "level up" => AnEffectNames(card, "level counter"),
            // CR 702.131 — the factory's trigger reads the city's blessing.
            "ascend" => AnEffectNames(card, "city's blessing"),
            _ => false,
        };
    }

    /// <summary>A triggered or activated ability on <paramref name="card"/>
    /// one of whose effects names <paramref name="words"/> as words.</summary>
    private static bool AnEffectNames(ICard card, string words)
    {
        var pattern = new System.Text.RegularExpressions.Regex(
            $@"(?<![A-Za-z]){System.Text.RegularExpressions.Regex.Escape(words)}(?![A-Za-z])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return card.Abilities.Any(a => a switch
        {
            TriggeredAbility t => t.Effects.Any(e => e.Description is { } d && pattern.IsMatch(d)),
            ActivatedAbility x => x.Effects.Any(e => e.Description is { } d && pattern.IsMatch(d)),
            _ => false,
        });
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
