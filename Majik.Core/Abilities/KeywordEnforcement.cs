using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Rules;

namespace Majik.Core.Abilities;

/// <summary>
/// #3963 — which printed keywords the engine is proven to enforce in a game.
/// A keyword counts as proven only when it is in a row of <see cref="Rows"/>:
/// an engine mechanism that acts on the keyword, with a real-game test for
/// that keyword through that mechanism (<c>ProvesKeywordMechanism</c>; the
/// guard requires one per keyword in every row). Any other printed keyword is
/// unproven: the snapshot lists it under <c>UnprovenKeywords</c> (no proof
/// that the engine enforces it; it may work) and deck coverage says "cannot
/// tell". Adding a keyword to a row needs its real-game test.
/// </summary>
public static class KeywordEnforcement
{
    public const string Combat = "combat";
    public const string Targeting = "targeting";
    public const string Timing = "timing";
    public const string KickerCostOffered = "kicker cost offered";
    public const string BinderTrigger = "keyword trigger";
    public const string CostReduction = "cost reduction";
    public const string ProtectionRule = "protection";
    public const string CyclingAbility = "cycling";
    public const string EquipAbility = "equip";
    public const string CastOption = "cast option";
    public const string CrewOrSaddleAbility = "crew or saddle";
    public const string NinjutsuAbility = "ninjutsu";
    public const string ZoneAbility = "hand or graveyard ability";

    /// <summary>The mechanisms, by name, with what each enforces.</summary>
    public static readonly IReadOnlyDictionary<string, string> Mechanisms = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Combat] = "combat (attack, block and damage rules) reads the keyword from the permanent (CR 506-511, 702)",
        [Targeting] = "target legality reads hexproof from the permanent (CR 702.11, 115.4)",
        [Timing] = "the casting-timing check reads flash from the card (CR 702.8)",
        [KickerCostOffered] = "the cast options offer the kicker cost (CR 702.33); the kicked effect is each card's own line, proven per card",
        [BinderTrigger] = "the card has the keyword's triggered ability, tagged with the keyword (prowess CR 702.108, undying 702.93, evoke 702.74, persist 702.79, modular 702.43, annihilator 702.86, cascade 702.85)",
        [CostReduction] = "the card has the keyword's cost reduction, read when its cost is determined (affinity CR 702.41, 601.2f)",
        [ProtectionRule] = "a ProtectionAbility with every printed quality, read by Rules/Protection for damage, blocking, targeting and attaching (CR 702.16)",
        [CyclingAbility] = "an activated ability whose cost discards the card for cycling, offered from the hand (CR 702.29)",
        [EquipAbility] = "an equip activated ability that attaches the Equipment (CR 702.6)",
        [CastOption] = "the printed flashback, suspend, spectacle or escape cost the cast options are built from, on a spell the game can cast (CR 702.34, 702.62, 702.118, 702.138)",
        [NinjutsuAbility] = "an activated ability of the card in the hand whose cost returns an unblocked attacking creature and which puts the card onto the battlefield tapped and attacking (CR 702.49)",
        [ZoneAbility] = "an activated ability of the card in its owner's hand or graveyard, built from the keyword line and tagged with the keyword and its zone (transmute CR 702.53, reinforce 702.77, unearth 702.84, scavenge 702.97, embalm 702.128, eternalize 702.129; CR 113.6)",
        [CrewOrSaddleAbility] = "an activated ability whose cost taps creatures with enough total power (crew CR 702.122, saddle 702.171); what \"saddled\" turns on is each card's own line, proven per card",
    };

    /// <summary>
    /// Each mechanism's keywords. Every keyword here has a real-game proof
    /// through its mechanism; a keyword without one is not in a row.
    /// "Protection" stands for every "Protection from …" (each printed
    /// quality must be on the card's protection ability).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Rows = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        [Combat] =
        [
            "Flying", "Reach", "Trample", "Deathtouch", "Vigilance", "Haste", "Lifelink",
            "Indestructible", "Menace", "Defender", "First strike", "Double strike",
            "Shadow", "Fear", "Islandwalk", "Swampwalk", "Wither", "Infect",
        ],
        [Targeting] = ["Hexproof"],
        [Timing] = ["Flash"],
        [KickerCostOffered] = ["Kicker"],
        [BinderTrigger] = ["Prowess", "Undying", "Evoke", "Persist", "Modular", "Annihilator", "Cascade"],
        [CostReduction] = ["Affinity"],
        [ProtectionRule] = ["Protection"],
        [CyclingAbility] = ["Cycling"],
        [EquipAbility] = ["Equip"],
        [CastOption] = ["Flashback", "Suspend", "Spectacle", "Escape"],
        [CrewOrSaddleAbility] = ["Crew", "Saddle"],
        [NinjutsuAbility] = ["Ninjutsu"],
        [ZoneAbility] = ["Transmute", "Reinforce", "Unearth", "Scavenge", "Embalm", "Eternalize"],
    };

    private static readonly Dictionary<string, string> RowOf = Rows
        .SelectMany(r => r.Value.Select(k => (Keyword: k, Mechanism: r.Key)))
        .ToDictionary(x => x.Keyword, x => x.Mechanism, StringComparer.OrdinalIgnoreCase);

    /// <summary>The row keyword <paramref name="keyword"/> belongs to: a
    /// trailing number is dropped ("Modular 1"), and every "Protection from
    /// …" is "Protection".</summary>
    public static string Family(string keyword)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        var k = System.Text.RegularExpressions.Regex.Replace(keyword.Trim(), @"\s+\d+$", "");
        return k.StartsWith("Protection from ", StringComparison.OrdinalIgnoreCase) ? "Protection" : k;
    }

    /// <summary>
    /// The mechanism (a key of <see cref="Rows"/>) proven to enforce
    /// <paramref name="keyword"/> on <paramref name="card"/>, or null when
    /// none is.
    /// </summary>
    public static string? EnforcedBy(ICard card, string keyword)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(keyword);
        var family = Family(keyword);
        if (!RowOf.TryGetValue(family, out var mechanism)) return null;
        var holds = mechanism switch
        {
            KickerCostOffered => PrintedCastCosts.Kicker(card) is not null,
            BinderTrigger => card.Abilities.OfType<TriggeredAbility>()
                .Any(t => string.Equals(t.KeywordName, family, StringComparison.OrdinalIgnoreCase)),
            CostReduction => card.Abilities.OfType<CostReductionAbility>()
                .Any(r => string.Equals(r.KeywordName, family, StringComparison.OrdinalIgnoreCase)),
            ProtectionRule => HasEveryQuality(card, keyword),
            CyclingAbility => card.Abilities.OfType<ActivatedAbility>().Any(a => a.Costs.OfType<DiscardSelfCost>().Any(c => c.Cycling)),
            EquipAbility => card.Abilities.OfType<EquipActivatedAbility>().Any(),
            NinjutsuAbility => card.Abilities.OfType<IActivatedAbility>().Any(Majik.Core.Keywords.Ninjutsu.IsNinjutsu),
            ZoneAbility => Majik.Core.Keywords.ZoneKeywords.AbilityOf(card, family) is { } zoned
                && ActivationZone.Of(zoned) == Majik.Core.Keywords.ZoneKeywords.Family(family)?.Zone,
            CrewOrSaddleAbility => card.Abilities.OfType<ActivatedAbility>()
                .Any(a => a.Label?.StartsWith(family + " ", StringComparison.OrdinalIgnoreCase) == true),
            // #3963 ruling — a cast option on a spell the game cannot cast
            // (no spell definition, #3836 / #4076) is never offered: not proven.
            CastOption => Majik.Core.Game.SpellSupport.HasADefinitionInAGame(card) && family.ToLowerInvariant() switch
            {
                "flashback" => PrintedCastCosts.Flashback(card) is not null,
                "suspend" => PrintedCastCosts.Suspend(card) is not null,
                "spectacle" => PrintedCastCosts.SpectacleCost(card) is not null,
                "escape" => card is Card { PrintedEscape: not null },
                _ => false,
            },
            _ => true,
        };
        return holds ? mechanism : null;
    }

    /// <summary>CR 702.16 — every printed quality ("black and from green")
    /// is a known quality of one of the card's protection abilities.</summary>
    private static bool HasEveryQuality(ICard card, string printed)
    {
        var wanted = ProtectionQuality.Parse(printed);
        if (wanted.Count == 0 || wanted.Any(q => !q.IsKnown)) return false;
        var held = card.Abilities.OfType<ProtectionAbility>().SelectMany(p => p.Qualities).ToList();
        return wanted.All(held.Contains);
    }
}
