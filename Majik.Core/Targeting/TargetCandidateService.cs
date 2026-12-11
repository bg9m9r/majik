using Majik.Core.Game;

namespace Majik.Core.Targeting;

/// <summary>
/// CR 115 — the central legal-target enumerator. Maps a free-text target
/// <c>Description</c> (e.g. "any target", "target creature or player") to a
/// <see cref="TargetCategory"/> and enumerates the complete legal candidate
/// pool for that category against the live game state — creatures, players,
/// planeswalkers, permanents, stack spells, graveyard cards.
///
/// <para>
/// It is the FALLBACK pool used by <see cref="TargetCollection"/> ONLY when a
/// card ships no machine-readable candidates (its <c>TargetRequest</c> resolves
/// to an empty pool). Bespoke target filters (color / controller /
/// power-toughness / mana-value filters) win and are never consulted here.
/// </para>
///
/// <para>
/// The riders the description states ("tapped", "power or toughness 1 or
/// less", "nonblack", "you control") filter the pool. The CR 608.2b
/// resolution recheck judges a target against this same pool, evaluated as
/// the spell or ability resolves (<see cref="StillMeetsTextReadRequest"/>,
/// #4403), so the choice and the recheck cannot drift.
/// </para>
/// </summary>
public static partial class TargetCandidateService
{
    /// <summary>
    /// Most-specific-first classification of a free-text target description.
    /// "spell" / "graveyard" are matched before "creature"/"player" so
    /// "target creature spell" → CreatureSpell (not Creature) and
    /// "target card in a graveyard" → GraveyardCard (not a permanent slot).
    /// </summary>
    internal static TargetCategory Classify(string? description)
    {
        var d = (description ?? string.Empty).ToLowerInvariant().Trim();
        if (d.Length == 0 || d.Contains("no target")) return TargetCategory.None;

        // CR 115.1 / 113.3 — abilities on the stack are targetable objects
        // ("target activated or triggered ability", "target triggered
        // ability or colorless spell", "target spell or ability"). Matched
        // first: these descriptions also contain "spell".
        if (StackKinds(d) is { } kinds && (kinds.Activated || kinds.Triggered))
            return TargetCategory.StackObject;

        if (d.Contains("graveyard")) return TargetCategory.GraveyardCard;
        if (PermanentHalfOfSpellOrPermanent(d) != null) return TargetCategory.SpellOrPermanent;
        if (SpellTypes(d) != null) return TargetCategory.Spell;
        if (d.Contains("noncreature spell")) return TargetCategory.NoncreatureSpell;
        if (d.Contains("creature spell")) return TargetCategory.CreatureSpell;
        if (d.Contains("spell")) return TargetCategory.Spell;

        if (NamesAnyTarget(d)) return TargetCategory.AnyTarget;

        // #4908 — a list of permanents ("artifact, creature, or planeswalker",
        // "creature or Vehicle", "land or nonblack creature") is each of its
        // alternatives, read as a phrase of its own. The two bare pairs with a
        // category of their own keep it.
        if (PermanentAlternatives(d) is { } alternatives && !IsBarePairWithItsOwnCategory(d))
            return alternatives.Count > 0 && alternatives.All(a => Classify(a) != TargetCategory.None)
                ? TargetCategory.PermanentTypes
                : TargetCategory.None;

        // "noncreature artifact" names no creature.
        var hasCreature = System.Text.RegularExpressions.Regex.IsMatch(d, @"(?<!non)(?<!non-)creature");
        // "target opponent or planeswalker" / "creature or opponent": an
        // opponent is a player for the combined categories.
        var hasPlayer = d.Contains("player")
            || (NamesOpponent(d) && (hasCreature || d.Contains("planeswalker")));
        var hasPw = d.Contains("planeswalker");
        if (hasCreature && hasPlayer) return TargetCategory.CreatureOrPlayer;
        if (hasCreature && hasPw) return TargetCategory.CreatureOrPlaneswalker;
        if (hasPlayer && hasPw) return TargetCategory.PlayerOrPlaneswalker;
        if (hasCreature) return TargetCategory.Creature;
        if (hasPw) return TargetCategory.Planeswalker;
        if (d.Contains("battle") && Word.Matches(TargetNounPhrase(d)).Any(m => Singular(m.Value) == "battle"))
            return hasPlayer || NamesOpponent(d) ? TargetCategory.BattleOrPlayer : TargetCategory.Battle;
        if (NamesOpponent(d)) return TargetCategory.Opponent;
        if (hasPlayer) return TargetCategory.Player;

        if (d.Contains("nonland permanent")) return TargetCategory.NonlandPermanent;
        if (d.Contains("permanent")) return TargetCategory.Permanent;
        if (d.Contains("artifact") && d.Contains("enchantment")) return TargetCategory.ArtifactOrEnchantment;
        if (d.Contains("artifact")) return TargetCategory.Artifact;
        if (d.Contains("enchantment")) return TargetCategory.Enchantment;
        if (d.Contains("land")) return TargetCategory.Land;
        // #4369 — CR 205.3: a target named by its subtype alone ("target
        // Forest", "another target Elf", "target attacking Assembly-Worker")
        // is a permanent with that subtype (SubtypeRider).
        if (SubtypeRider(d) != null) return TargetCategory.Permanent;
        // CR 111.1. A token named without a card type is a permanent; the
        // characteristic filter checks its token status.
        if (d.Contains("target token")) return TargetCategory.Permanent;
        return TargetCategory.None;
    }
}

public static partial class TargetCandidateService
{
    /// <summary>"creature or planeswalker" and "artifact or enchantment", with
    /// nothing said of either alternative alone.</summary>
    private static bool IsBarePairWithItsOwnCategory(string d)
    {
        var phrase = ControllerSuffix.Replace(LeadingQuantifier.Replace(TargetNounPhrase(d), string.Empty), string.Empty);
        var parts = ListSeparator.Split(phrase).Select(p => Singular(p.Trim())).ToList();
        return parts.Count == 2
            && (parts.ToHashSet().SetEquals(new[] { "creature", "planeswalker" })
                || parts.ToHashSet().SetEquals(new[] { "artifact", "enchantment" }));
    }
}

/// <summary>
/// CR 115 — the coarse target category a free-text target description maps to.
/// Drives <see cref="TargetCandidateService.GatherCandidates"/> (which pool to
/// enumerate) and <see cref="TargetCandidateService.BuildLegalityPredicate"/>
/// (the CR 608.2b resolution-recheck fallback).
/// </summary>
public enum TargetCategory
{
    None,
    /// <summary>"target spell or permanent" / "spell or creature": a spell, or
    /// a permanent of the named kind.</summary>
    SpellOrPermanent,
    AnyTarget,
    Creature,
    Player,
    Opponent,
    CreatureOrPlayer,
    CreatureOrPlaneswalker,
    PlayerOrPlaneswalker,
    Planeswalker,
    Permanent,
    NonlandPermanent,
    Artifact,
    Enchantment,
    Land,
    Spell,
    NoncreatureSpell,
    CreatureSpell,
    GraveyardCard,
    /// <summary>"target artifact or enchantment" — both types (it classified
    /// as Artifact before, so an enchantment was not offered).</summary>
    ArtifactOrEnchantment,
    /// <summary>A spell or ability on the stack — "target activated or
    /// triggered ability", "target triggered ability or colorless spell",
    /// "target spell or ability" (CR 115.1, 113.3). Which kinds qualify is
    /// read from the description.</summary>
    StackObject,
    /// <summary>A list of permanents, "target artifact, creature, or
    /// planeswalker", "target creature or Vehicle", "target land or nonblack
    /// creature": a legal target of any one alternative, each read as a
    /// phrase of its own (CR 115.1,
    /// <see cref="TargetCandidateService.PermanentAlternatives"/>).</summary>
    PermanentTypes,
    Battle,
    BattleOrPlayer,
}
