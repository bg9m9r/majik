using Majik.Core.Cards;
using Majik.Core.Effects;

namespace Majik.Core.Combat;

/// <summary>
/// Pure functions answering "is this attack / block declaration legal?"
/// per CR 508/509 + keyword interactions. CombatFlow consults these
/// before accepting a CombatPlan / BlockPlan.
/// </summary>
public static class BlockLegality
{
    /// <summary>
    /// CR 508.1a / 508.1c — a creature can attack unless it has defender or
    /// summoning sickness (without haste), is tapped, or is under a "can't
    /// attack" effect (Pacifism, Orim's Chant). <paramref name="effects"/> is
    /// the game's continuous-effects service; null reads the creature's own.
    /// </summary>
    public static bool CanAttack(Permanent creature, out string reason, ContinuousEffectsService? effects = null)
    {
        if (!creature.IsEffectivelyCreature())
        {
            reason = "it is not a creature";
            return false;
        }
        if ((effects ?? creature.ActiveEffects)?.HasRestriction(creature, CombatRestriction.CannotAttack) == true)
        {
            reason = "an effect says it can't attack";
            return false;
        }
        // CR 702.3b — defender forbids attacking, UNLESS an effect lets this
        // creature attack "as though it didn't have defender" this turn
        // (CR 508.1a relaxation — Nivix Cyclops). The flag is a per-turn
        // permission grant; the creature still has the defender keyword, it is
        // merely permitted to be declared as an attacker.
        if (CombatAbilities.HasDefender(creature)
            && !(creature is Creature cr && cr.CanAttackAsThoughItDidntHaveDefenderThisTurn))
        {
            reason = "creature has defender";
            return false;
        }
        if (creature.IsTapped)
        {
            reason = "creature is tapped";
            return false;
        }
        if (creature.HasSummoningSickness && !CombatAbilities.HasHaste(creature))
        {
            reason = "creature has summoning sickness";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    /// <summary>
    /// CR 509.1a / 509.1b — whether <paramref name="blocker"/> may block
    /// <paramref name="attacker"/>: the blocker is an untapped creature that
    /// can block, and every restriction between the two is obeyed (flying and
    /// reach, "can block only creatures with flying", "can't be blocked except
    /// by …", protection, "can't block" and "can't be blocked" effects).
    /// Restrictions on the whole declaration (menace, "can't block alone",
    /// must-block requirements) are checked by
    /// <see cref="CombatDeclarationRules.ValidateBlocks"/>.
    /// <paramref name="effects"/> is the game's continuous-effects service;
    /// null reads the creatures' own.
    /// </summary>
    public static bool CanBlock(Permanent blocker, Permanent attacker, out string reason, ContinuousEffectsService? effects = null)
    {
        if (!blocker.IsEffectivelyCreature())
        {
            reason = "blocker is not a creature";
            return false;
        }
        if (blocker.IsTapped)
        {
            reason = "blocker is tapped";
            return false;
        }
        if (CombatAbilities.HasCantBlock(blocker))
        {
            reason = "blocker can't block";
            return false;
        }
        var fx = effects ?? blocker.ActiveEffects ?? attacker.ActiveEffects;
        if (fx?.HasRestriction(blocker, CombatRestriction.CannotBlock) == true)
        {
            reason = "an effect says the blocker can't block";
            return false;
        }
        if (fx?.HasRestriction(attacker, CombatRestriction.CannotBeBlocked) == true)
        {
            reason = "attacker can't be blocked";
            return false;
        }
        if (AttackerProtectedFrom(attacker, blocker))
        {
            reason = "attacker has protection from the blocker";
            return false;
        }
        if (CombatAbilities.HasFlying(attacker) && !CombatAbilities.CanBlockFlying(blocker))
        {
            reason = "attacker has flying; blocker lacks flying or reach";
            return false;
        }

        // CR 509.1b — "This creature can block only creatures with flying"
        // (Brazen Borrower, Shacklegeist, Pinnacle Emissary's Drone token). The
        // symmetric counterpart to the flyer check above: such a blocker may be
        // declared only against a flying attacker.
        if (CombatAbilities.CanBlockOnlyCreaturesWithFlying(blocker)
            && !CombatAbilities.HasFlying(attacker))
        {
            reason = "blocker can block only creatures with flying; attacker has no flying";
            return false;
        }

        // CR 509.1b — any "can't be blocked except by …" restriction on the
        // attacker must be satisfied. Restrictions intersect: a would-be
        // blocker must satisfy EVERY active CantBeBlockedExceptByEffect
        // attached to this attacker. The effect is queried via the
        // attacker's ActiveEffects service (CR 613); attackers without an
        // attached service simply have no such restrictions.
        if (!CantBeBlockedExceptBySatisfied(attacker, blocker))
        {
            reason = "attacker has \"can't be blocked except by …\" restriction not satisfied";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>CR 702.16 — protection from a quality the blocker has (a
    /// colour, read from its effective colours, or a creature type) means the
    /// attacker can't be blocked by it.</summary>
    private static bool AttackerProtectedFrom(Permanent attacker, Permanent blocker)
    {
        foreach (var c in blocker.GetEffectiveColors())
        {
            if (Majik.Core.Rules.Protection.HasProtectionFromColor(attacker, c)) return true;
        }
        return Majik.Core.Rules.Protection.HasProtectionFromSubtype(attacker, blocker);
    }

    /// <summary>
    /// CR 509.1b — walks the attacker's <see cref="Creature.ActiveEffects"/>
    /// for every active <see cref="CantBeBlockedExceptByEffect"/> and returns
    /// true iff EVERY predicate accepts <paramref name="blocker"/>. Multiple
    /// restrictions intersect — any single one rejecting the blocker forbids
    /// the block.
    /// </summary>
    public static bool CantBeBlockedExceptBySatisfied(Permanent attacker, Permanent blocker)
    {
        var svc = attacker.ActiveEffects;
        if (svc == null) return true;
        return svc.CanBlockUnderExceptByRestrictions(attacker, blocker);
    }

    /// <summary>
    /// CR 702.110a — menace: can't be blocked except by two or more creatures.
    /// Returns true iff this attacker's menace restriction is satisfied by
    /// the declared blocker count (or it has no menace).
    /// </summary>
    public static bool MenaceSatisfied(Permanent attacker, int blockerCount)
    {
        if (!CombatAbilities.HasMenace(attacker)) return true;
        if (blockerCount == 0) return true; // unblocked is fine; menace only restricts who CAN block
        return blockerCount >= 2;
    }

    /// <summary>
    /// CR 509.1b — parameterised "can't be blocked except by N or more
    /// creatures" restriction (e.g. Troll of Khazad-dûm requires N≥3).
    /// Returns true iff no such restriction exists on the attacker, or the
    /// <paramref name="blockerCount"/> is zero (going unblocked is always
    /// legal — the restriction only governs who may participate in a block),
    /// or <paramref name="blockerCount"/> ≥ N.
    /// </summary>
    public static bool MinBlockersSatisfied(Permanent attacker, int blockerCount)
    {
        var n = CombatAbilities.GetMinBlockerRestriction(attacker);
        if (n == null) return true;
        if (blockerCount == 0) return true; // unblocked is always legal
        return blockerCount >= n.Value;
    }
}
