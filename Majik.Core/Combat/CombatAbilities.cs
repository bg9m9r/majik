using Majik.Core.Abilities;
using Majik.Core.Cards;

namespace Majik.Core.Combat;

/// <summary>
/// Lookups for combat-relevant keywords, read through the layers (CR 613) when
/// they are wired, else from the creature's <see cref="KeywordAbility"/>
/// markers. No reader looks at the markers alone.
/// </summary>
public static class CombatAbilities
{
    public static bool HasFirstStrike(Permanent c) => Has(c, "First strike");
    public static bool HasDoubleStrike(Permanent c) => Has(c, "Double strike");
    internal static bool HasFirstOrDoubleStrike(Permanent c) => Has(c, "First strike", "Double strike");
    private const string PlaneswalkerTrample = "Trample over planeswalkers";
    public static bool HasTrample(Permanent c) => Has(c, "Trample", PlaneswalkerTrample);
    internal static bool HasTrampleOverPlaneswalkers(Permanent c) => Has(c, PlaneswalkerTrample);
    public static bool HasDeathtouch(Permanent c) => Has(c, "Deathtouch");
    public static bool HasVigilance(Permanent c) => Has(c, "Vigilance");
    public static bool HasHaste(Permanent c) => Has(c, "Haste");
    public static bool HasReach(Permanent c) => Has(c, "Reach");
    public static bool HasFlying(Permanent c) => Has(c, "Flying");
    public static bool HasLifelink(Permanent c) => Has(c, "Lifelink");
    public static bool HasIndestructible(Permanent c) => Has(c, "Indestructible");
    public static bool HasMenace(Permanent c) => Has(c, "Menace");
    public static bool HasDefender(Permanent c) => Has(c, "Defender");
    public static bool HasShadow(Permanent c) => Has(c, "Shadow");
    public static bool HasHorsemanship(Permanent c) => Has(c, "Horsemanship");
    public static bool HasFear(Permanent c) => Has(c, "Fear");
    public static bool HasIntimidate(Permanent c) => Has(c, "Intimidate");
    public static bool HasSkulk(Permanent c) => Has(c, "Skulk");
    /// <summary>Whether the creature has the keyword (read through the layer
    /// system when wired), compared case-insensitively.</summary>
    public static bool HasKeyword(Permanent c, string keyword) => Has(c, keyword);

    /// <summary>
    /// CR 509.1a — true when <paramref name="c"/> has an intrinsic "can't block"
    /// restriction (recorded as a <c>"CantBlock"</c> <see cref="KeywordAbility"/>
    /// marker on the creature itself, e.g. Mirrex's Phyrexian Mite token's quoted
    /// "This token can't block."). Distinct from the per-turn effect-installed
    /// <see cref="CombatRestriction.CannotBlock"/> (Falter / Magmatic Chasm) which
    /// CombatValidator checks separately — this is the printed/granted static.
    /// A creature with this restriction can't be declared as a blocker.
    /// </summary>
    public static bool HasCantBlock(Permanent c) => Has(c, "CantBlock");

    /// <summary>
    /// CR 702.90a — Wither. A source with wither deals damage to creatures
    /// in the form of -1/-1 counters (CR 702.90b). Read at every
    /// creature-damage application site so the -1/-1-counter form is applied
    /// consistently across combat and noncombat (fight / ability) damage.
    /// </summary>
    public static bool HasWither(Permanent c) => Has(c, "Wither");

    /// <summary>
    /// CR 702.90c — Infect. A source with infect deals damage to creatures
    /// in the form of -1/-1 counters (identical creature-damage form as
    /// wither) and to players in the form of poison counters. Only the
    /// creature-damage form is consumed by
    /// <see cref="DealsCreatureDamageAsMinusCounters"/>; the player → poison
    /// form is handled separately (see <see cref="InfectDamageReplacement"/>).
    /// </summary>
    public static bool HasInfect(Permanent c) => Has(c, "Infect");

    /// <summary>
    /// CR 702.90b / 702.90c — true when <paramref name="source"/> deals
    /// damage to CREATURES as -1/-1 counters instead of marked damage, i.e.
    /// it has wither or infect. Centralized so combat and noncombat
    /// (fight / ability) creature-damage paths agree on the counter form.
    /// </summary>
    public static bool DealsCreatureDamageAsMinusCounters(Permanent? source) =>
        source != null && (HasWither(source) || HasInfect(source));

    /// <summary>
    /// CR 702.90c — true when <paramref name="source"/> deals damage to
    /// PLAYERS as poison counters instead of life loss, i.e. it has infect
    /// (wither does NOT — wither only changes the form of damage to
    /// creatures). Centralized so combat and noncombat player-damage paths
    /// agree on the poison-counter form.
    /// </summary>
    public static bool DealsPlayerDamageAsPoison(Permanent? source) =>
        source != null && HasInfect(source);

    /// <summary>
    /// CR 702.164a-b — Toxic N. The total toxic value of
    /// <paramref name="source"/>: the sum of N of every toxic ability it has
    /// now, 0 if it has none. Toxic does not change the form of damage; the
    /// poison it gives is a further result of combat damage to a player
    /// (CR 702.164c), given by <see cref="Effects.DamageFunnel"/>.
    /// </summary>
    public static int GetToxic(Permanent? source) =>
        Values(source, "Toxic").Where(n => n > 0).Sum();

    /// <summary>
    /// CR 509.1b — returns the minimum number of blockers required to
    /// legally block this creature (from a
    /// <see cref="KeywordAbility"/> with keyword
    /// <c>"CantBeBlockedExceptByMinBlockers"</c> and
    /// <see cref="KeywordAbility.Arg"/> = N), or null if no such
    /// restriction exists. Every such restriction applies, so the largest N.
    /// Menace is NOT counted here — use <see cref="HasMenace"/> for the
    /// two-or-more check.
    /// </summary>
    public static int? GetMinBlockerRestriction(Permanent? c) =>
        Values(c, "CantBeBlockedExceptByMinBlockers").Max(n => (int?)n);

    public static bool CanBlockFlying(Permanent c) => HasFlying(c) || HasReach(c);

    /// <summary>
    /// CR 509.1b — true when <paramref name="c"/> carries the
    /// "This creature can block only creatures with flying" rider (recorded as
    /// a <c>"CanBlockOnlyFlying"</c> <see cref="KeywordAbility"/> marker, e.g.
    /// Brazen Borrower, Shacklegeist, Pinnacle Emissary's Drone token). This is
    /// the SYMMETRIC counterpart to <see cref="CanBlockFlying"/>: where flying
    /// (CR 702.9b) restricts which creatures may block a flyer, this restricts
    /// which creatures THIS creature may block — it can be declared as a blocker
    /// only against an attacker that has flying. Read as either a printed
    /// <see cref="KeywordAbility"/> (the factory-stamped form) or the
    /// layer-computed keyword set (a granted instance), like every other marker
    /// in this class.
    /// </summary>
    public static bool CanBlockOnlyCreaturesWithFlying(Permanent? c) =>
        c != null && Has(c, "CanBlockOnlyFlying");

    /// <summary>
    /// CR 509.1c / 509.1g — the "all creatures able to block this creature
    /// do so" requirement (Lure / Breaker of Armies / Nemesis Mask family).
    /// Returns true iff this attacker carries the
    /// <c>"MustBeBlockedByAllAble"</c> marker — either as a printed
    /// <see cref="KeywordAbility"/> (Breaker of Armies, inherent static) or
    /// in the layer-computed keyword set (an Aura/Equipment grant). Consulted
    /// at declare-blockers to force every creature able to block this
    /// attacker (and not otherwise required elsewhere) to do so.
    /// </summary>
    public static bool MustBeBlockedByAllAble(Permanent? c) =>
        c != null && Has(c, "MustBeBlockedByAllAble");

    /// <summary>
    /// CR 508.1a / 702.43 — the "attacks each combat if able" / "attacks this
    /// combat if able" must-attack combat restriction. Returns true iff this
    /// creature carries the <c>"AttacksEachCombat"</c> marker (the permanent
    /// static — Ulamog's Crusher, Insatiable Gorgers) OR the
    /// <c>"AttacksThisCombat"</c> marker (the one-combat instance the Legion
    /// Warboss begin-combat token gains: "attacks this combat if able"). Either
    /// marker is read from a printed <see cref="KeywordAbility"/> (the factory-
    /// stamped form) or the layer-computed keyword set (a granted instance).
    ///
    /// Both forms impose the SAME declaration-time obligation (CR 508.1a — a
    /// creature that must attack is declared as an attacker if it is able);
    /// they differ only in duration, which is irrelevant to a per-combat
    /// must-attack check. Consulted at declare-attackers so such a creature is
    /// forced into combat even when its controller's agent omits it; mirrors
    /// the must-block enforcement of <see cref="MustBeBlockedByAllAble"/>.
    /// </summary>
    public static bool MustAttackEachCombat(Permanent? c) =>
        c != null && (Has(c, "AttacksEachCombat") || Has(c, "AttacksThisCombat"));

    /// <summary>The numbers of a numbered keyword, read through the layers as
    /// <see cref="Has"/> reads the keyword (CR 613.1f: lost abilities have
    /// none; a copy has the copied ones).</summary>
    private static IEnumerable<int> Values(Permanent? creature, string keyword)
    {
        if (creature == null) return [];
        if (creature.ActiveEffects != null)
            return creature.ActiveEffects.Compute(creature).ValuesOf(keyword);
        return creature.Abilities
            .OfType<KeywordAbility>()
            .Where(k => k.Arg is not null && string.Equals(k.Keyword, keyword, StringComparison.OrdinalIgnoreCase))
            .Select(k => k.Arg!.Value);
    }

    private static bool Has(Permanent? creature, string keyword, string? alternate = null)
    {
        if (creature == null) return false;

        // Layer system source-of-truth, when wired (CR 613). Compute via the
        // PERMANENT overload (not Compute(Creature)) — a creature-front DFC
        // flipped to a NON-creature back (CR 711, e.g. a planeswalker back)
        // computes a plain PermanentCharacteristics, and Compute(Creature)
        // would throw casting it to CreatureCharacteristics. The keyword set
        // lives on the base PermanentCharacteristics, so this reads correctly
        // for both shapes.
        if (creature.ActiveEffects != null)
        {
            return creature.ActiveEffects.ContainsKeyword(creature, keyword, alternate);
        }

        // Fallback: printed KeywordAbility markers.
        return creature.Abilities
            .OfType<KeywordAbility>()
            .Any(k => string.Equals(k.Keyword, keyword, StringComparison.OrdinalIgnoreCase)
                || alternate is not null && string.Equals(k.Keyword, alternate, StringComparison.OrdinalIgnoreCase));
    }
}
