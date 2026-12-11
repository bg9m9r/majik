using System;
using System.Collections.Generic;
using System.Linq;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.Targeting;

public static partial class TargetCandidateService
{
    /// <summary>
    /// CR 608.2b — a coarse, category-derived legality predicate used as the
    /// resolution-recheck FALLBACK for spells that ship no per-card predicate.
    /// Returns null for <see cref="TargetCategory.None"/> (the caller keeps its
    /// own predicate / runs no recheck). Tests only the object's TYPE against
    /// the category (a creature stayed a creature, a player stayed a player);
    /// finer per-card constraints ("power 1 or less") are the card's own
    /// predicate's job. Honest enough to counter a spell whose only target
    /// changed type/zone (creature destroyed, became a non-creature), never
    /// over-strict.
    /// </summary>
    public static Func<object, bool>? BuildLegalityPredicate(string? description)
    {
        var category = CategoryPredicate(description);
        if (category == null) return null;
        // #4908 — a list of permanents: each alternative carries its own riders.
        if (Classify(description) == TargetCategory.PermanentTypes) return category;
        // CR 105.2 / 202.3 / 205 — the target's colour, type and mana value
        // words still hold as it resolves ("nonblack creature").
        if (CharacteristicRider(description) == null && CardManaValueRider(description) == null
            && KeywordAbilityRider(description) == null && SubtypeRider(description) == null) return category;
        return o => category(o) && MeetsCharacteristicRiders(o, description);
    }

    /// <summary>
    /// #4191 — CR 303.4c, 704.5m: whether <paramref name="o"/> is an object
    /// <paramref name="description"/> describes as things are now, with
    /// <paramref name="you"/> as the "you" of its controller words: the
    /// category, the controller qualifier and the characteristic and state
    /// riders that <see cref="GatherCandidates(string?, Majik.Core.Game.GameContext, Player)"/>
    /// applies, without the question of whether it can be targeted (hexproof,
    /// shroud: CR 702.11, 702.18).
    /// What an Aura's enchant ability asks of the object it is attached to.
    /// </summary>
    public static bool MatchesPhrase(object o, string? description, Player you)
    {
        ArgumentNullException.ThrowIfNull(o);
        ArgumentNullException.ThrowIfNull(you);
        // #4908 — a list of permanents ("creature or Vehicle", "land or
        // nonblack creature"): the object is one of the alternatives, each
        // with its own words and controller. Read whole, a word of one
        // alternative would be asked of all of them.
        if (Classify(description) == TargetCategory.PermanentTypes)
            return PermanentAlternatives(description)!.Any(a => MatchesPhrase(o, a, you));
        if (CategoryPredicate(description) is not { } category || !category(o)) return false;
        var controlledBy = ControllerQualifier(d0: description);
        if (controlledBy != 0 && o is Permanent perm
            && (controlledBy > 0) != ReferenceEquals(perm.Controller, you)) return false;
        return MeetsCharacteristicRiders(o, description);
    }

    // CR 205.1b / 613.1d — a target's types are its current ones: an animated
    // land is still a legal "target creature" as the spell resolves, a
    // permanent whose creature type was removed is not (#4348).
    private static bool IsCreature(object o) => CurrentTypes.IsCreature(o);
    private static bool IsPlaneswalker(object o) => o is Permanent p && p.IsEffectivePlaneswalker();

    private static Func<object, bool> AnyAlternative(IReadOnlyList<string> alternatives)
    {
        var each = alternatives.Select(BuildLegalityPredicate).OfType<Func<object, bool>>().ToList();
        return o => each.Any(p => p(o));
    }

    private static Func<object, bool>? CategoryPredicate(string? description)
    {
        var cat = Classify(description);
        return cat switch
        {
            TargetCategory.None => null,
            TargetCategory.AnyTarget => o => o is Player || o is ICard card && DamageTargeting.IsAnyDamageTarget(card),
            TargetCategory.Battle => o => o is Permanent { IsBattle: true },
            TargetCategory.BattleOrPlayer => o => o is Player or Permanent { IsBattle: true },
            TargetCategory.Creature => IsCreature,
            TargetCategory.Planeswalker => IsPlaneswalker,
            TargetCategory.Player => o => o is Player,
            TargetCategory.Opponent => o => o is Player,
            TargetCategory.CreatureOrPlayer => o => IsCreature(o) || o is Player,
            TargetCategory.CreatureOrPlaneswalker => o => IsCreature(o) || IsPlaneswalker(o),
            TargetCategory.PlayerOrPlaneswalker => o => o is Player || IsPlaneswalker(o),
            TargetCategory.Permanent => o => o is Permanent,
            // CR 613.1d — by the types the permanent has now (#4908).
            TargetCategory.NonlandPermanent => o => o is Permanent p && !HasCardType(p, CardType.Land),
            TargetCategory.Artifact => o => o is Permanent p && HasCardType(p, CardType.Artifact),
            TargetCategory.Enchantment => o => o is Permanent p && HasCardType(p, CardType.Enchantment),
            TargetCategory.Land => o => o is Permanent p && HasCardType(p, CardType.Land),
            TargetCategory.ArtifactOrEnchantment => o => o is Permanent p
                && (HasCardType(p, CardType.Artifact) || HasCardType(p, CardType.Enchantment)),
            TargetCategory.Spell => o => o is Majik.Core.Spells.ISpell,
            TargetCategory.NoncreatureSpell => o => o is Majik.Core.Spells.ISpell s && !SpellIsCreature(s),
            TargetCategory.CreatureSpell => o => o is Majik.Core.Spells.ISpell s && SpellIsCreature(s),
            TargetCategory.GraveyardCard => o => o is ICard,
            TargetCategory.StackObject => o => IsStackKind(o, description),
            TargetCategory.PermanentTypes => AnyAlternative(PermanentAlternatives(description)!),
            TargetCategory.SpellOrPermanent => o => o is Majik.Core.Spells.ISpell
                || (BuildLegalityPredicate(PermanentHalfOfSpellOrPermanent(description)) is { } half && half(o)),
            _ => null,
        };
    }
}
