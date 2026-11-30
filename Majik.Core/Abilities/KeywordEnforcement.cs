using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.ValueObjects;

namespace Majik.Core.Abilities;

/// <summary>
/// #3963 — which printed keywords the engine enforces in a game. A keyword
/// counts as enforced only on proof: an engine mechanism that acts on it for
/// any card that has it, listed in <see cref="Mechanisms"/> and proven by a
/// real-game test (<c>KeywordEnforcementInAGameTests</c>; its guard requires
/// one test per mechanism). A keyword no listed mechanism covers is not
/// claimed as enforced, even when a factory may wire it some other way: the
/// snapshot lists it under <c>NotEnforcedKeywords</c> and deck coverage says
/// "cannot tell". Adding a mechanism here needs its real-game test.
/// </summary>
public static class KeywordEnforcement
{
    /// <summary>The mechanisms, by name, with what each enforces.</summary>
    public static readonly IReadOnlyDictionary<string, string> Mechanisms = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Combat] = "combat (attack, block and damage rules) reads the keyword from the permanent (CR 702.2-702.19, 702.28-702.31, 702.36, 702.90, 702.118, 702.164)",
        [Targeting] = "target legality reads hexproof and shroud from the permanent (CR 702.11, 702.18, 115.4)",
        [Timing] = "the casting-timing check reads flash from the card (CR 702.8)",
        [KickerOption] = "the cast options offer the kicker cost of a card with kicker (CR 702.33)",
        [BinderTrigger] = "the keyword binder builds the keyword's triggered ability for the card (prowess CR 702.108, undying 702.93, evoke 702.74)",
        [ProtectionRule] = "a ProtectionAbility of the printed quality, read by Rules/Protection for damage, blocking, targeting and attaching (CR 702.16)",
        [CyclingAbility] = "an activated ability whose cost discards the card for cycling, offered from the hand (CR 702.29)",
        [EquipAbility] = "an equip activated ability that attaches the Equipment (CR 702.6)",
        [CastOption] = "a printed flashback, suspend or spectacle cost the cast options offer (CR 702.34, 702.62, 702.137)",
    };

    public const string Combat = "combat";
    public const string Targeting = "targeting";
    public const string Timing = "timing";
    public const string KickerOption = "kicker";
    public const string BinderTrigger = "binder trigger";
    public const string ProtectionRule = "protection";
    public const string CyclingAbility = "cycling";
    public const string EquipAbility = "equip";
    public const string CastOption = "cast option";

    private static readonly HashSet<string> CombatKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Flying", "Reach", "Trample", "Deathtouch", "Vigilance", "Haste", "Lifelink",
        "Indestructible", "Menace", "Defender", "First strike", "Double strike",
        "Shadow", "Horsemanship", "Fear", "Intimidate", "Skulk",
        "Plainswalk", "Islandwalk", "Swampwalk", "Mountainwalk", "Forestwalk", "Desertwalk",
        "Wither", "Infect", "Toxic",
    };

    private static readonly HashSet<string> BinderTriggerKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "Prowess", "Undying", "Evoke",
    };

    private static readonly (string Name, ManaColor Color)[] Colors =
    {
        ("white", ManaColor.White), ("blue", ManaColor.Blue), ("black", ManaColor.Black),
        ("red", ManaColor.Red), ("green", ManaColor.Green),
    };

    /// <summary>
    /// The mechanism (a key of <see cref="Mechanisms"/>) that enforces
    /// <paramref name="keyword"/> on <paramref name="card"/>, or null when none
    /// is proven to. A trailing number ("Toxic 1") is ignored.
    /// </summary>
    public static string? EnforcedBy(ICard card, string keyword)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(keyword);
        var k = System.Text.RegularExpressions.Regex.Replace(keyword.Trim(), @"\s+\d+$", "");
        if (CombatKeywords.Contains(k)) return Combat;
        if (k.Equals("Hexproof", StringComparison.OrdinalIgnoreCase) || k.Equals("Shroud", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("Hexproof from ", StringComparison.OrdinalIgnoreCase)) return Targeting;
        if (k.Equals("Flash", StringComparison.OrdinalIgnoreCase)) return Timing;
        if (k.Equals("Kicker", StringComparison.OrdinalIgnoreCase) || k.Equals("Multikicker", StringComparison.OrdinalIgnoreCase)) return KickerOption;
        if (BinderTriggerKeywords.Contains(k))
            return card.Abilities.OfType<TriggeredAbility>().Any(t => string.Equals(t.KeywordName, k, StringComparison.OrdinalIgnoreCase))
                ? BinderTrigger : null;
        if (k.StartsWith("Protection from ", StringComparison.OrdinalIgnoreCase))
        {
            // "Protection from black and from red": every quality must be protected.
            var qualities = System.Text.RegularExpressions.Regex.Split(k["Protection from ".Length..], @"\s*(?:,\s*and\s+from|,\s*from|\s+and\s+from)\s+",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return qualities.All(q => HasProtection(card, q.Trim())) ? ProtectionRule : null;
        }
        if (k.EndsWith("cycling", StringComparison.OrdinalIgnoreCase))
            return card.Abilities.OfType<ActivatedAbility>().Any(a => a.Costs.OfType<DiscardSelfCost>().Any(c => c.Cycling))
                ? CyclingAbility : null;
        if (k.Equals("Equip", StringComparison.OrdinalIgnoreCase))
            return card.Abilities.OfType<EquipActivatedAbility>().Any() ? EquipAbility : null;
        return k.ToLowerInvariant() switch
        {
            "flashback" => card is Card { PrintedFlashback: { UnsupportedCost: null } } ? CastOption : null,
            "suspend" => card is Card { PrintedSuspend: not null } ? CastOption : null,
            "spectacle" => card is Card { PrintedSpectacleCost: not null } ? CastOption : null,
            _ => null,
        };
    }

    /// <summary>CR 702.16 — the card has a protection ability of exactly the
    /// printed quality: a colour (or "everything") as Rules/Protection reads
    /// it, else a ProtectionAbility whose quality is the printed text.</summary>
    private static bool HasProtection(ICard card, string quality)
    {
        if (quality.Equals("everything", StringComparison.OrdinalIgnoreCase))
            return Majik.Core.Rules.Protection.HasProtectionFromEverything(card);
        var color = Colors.FirstOrDefault(c => c.Name.Equals(quality, StringComparison.OrdinalIgnoreCase));
        if (color.Name is not null) return Majik.Core.Rules.Protection.HasProtectionFromColor(card, color.Color);
        return card.Abilities.OfType<ProtectionAbility>()
            .Any(p => string.Equals(p.Quality, quality, StringComparison.OrdinalIgnoreCase));
    }
}
