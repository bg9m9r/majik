using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;

namespace Majik.Core.Combat;

/// <summary>
/// CR 510 damage assignment + resolution, extracted from
/// <see cref="CombatManager"/>. Handles both the first-strike sub-step
/// and the regular damage step; the coordinator decides when to invoke
/// which.
///
/// Trample distribution (CR 702.19), deathtouch lethal-damage shortcut
/// (CR 702.2), and per-blocker assignment all live here so the combat
/// orchestrator stays focused on step transitions.
/// </summary>
public sealed class CombatDamageAssigner
{
    private readonly IEventBus? _eventBus;

    public CombatDamageAssigner(IEventBus? eventBus = null)
    {
        _eventBus = eventBus;
    }

    /// <summary>True if any creature in the combat will deal damage during
    /// the first-strike sub-step (CR 702.7 / 702.4).</summary>
    public bool HasFirstStrikeDamage(Combat combat)
        => combat.Attackers.Any(a => a.CanDealFirstStrikeDamage())
        || combat.GetAllBlockers().Any(b => b.CanDealFirstStrikeDamage());

    /// <summary>Assign and resolve a single damage sub-step. Pass
    /// <paramref name="isFirstStrike"/>=true for the 510a sub-step,
    /// false for the regular 510b step.</summary>
    public void AssignAndResolve(Combat combat, bool isFirstStrike)
    {
        if (isFirstStrike)
        {
            foreach (var attacker in combat.Attackers)
            {
                if (attacker.CanDealFirstStrikeDamage()) Assign(attacker);
            }
        }
        else
        {
            foreach (var attacker in combat.Attackers)
            {
                if (attacker.CanDealRegularDamage()) Assign(attacker);
            }
        }

        Resolve(combat, isFirstStrike);
    }

    /// <summary>Clear assigned-damage trackers so the regular-damage step
    /// can repopulate them after first strike resolves.</summary>
    public void Reset(Combat combat)
    {
        foreach (var attacker in combat.Attackers)
        {
            attacker.ResetDamageAssignment();
            foreach (var blocker in attacker.Blockers)
            {
                blocker.ResetDamageAssignment();
            }
        }
    }

    /// <summary>Every creature (attacker + blocker) currently in this
    /// combat. Useful for SBA checks that need the combat-scoped card
    /// universe.</summary>
    public IEnumerable<ICard> GetCombatCreatures(Combat combat)
    {
        foreach (var attacker in combat.Attackers)
        {
            yield return attacker.Creature;
        }
        foreach (var blocker in combat.GetAllBlockers())
        {
            yield return blocker.Creature;
        }
    }

    private void Assign(Attacker attacker)
    {
        int remainingPower = attacker.GetPower();

        if (attacker.Blockers.Count == 0)
        {
            attacker.AssignDamage(remainingPower);
            return;
        }

        foreach (var blocker in attacker.Blockers)
        {
            if (remainingPower <= 0) break;

            int lethalDamage = CalculateLethalDamage(blocker.Creature, attacker.HasDeathtouch);
            int assignedDamage = attacker.HasTrample
                ? Math.Min(lethalDamage, remainingPower)
                : remainingPower;

            blocker.AssignDamage(assignedDamage);
            attacker.AssignDamage(assignedDamage);
            remainingPower -= assignedDamage;
        }

        // CR 702.19b — trampling excess hits target.
        if (attacker.HasTrample && remainingPower > 0)
        {
            attacker.AssignDamage(remainingPower);
        }
    }

    private static int CalculateLethalDamage(Permanent creature, bool hasDeathtouch)
        => hasDeathtouch ? 1 : creature.GetEffectiveToughness();

    // CR 510.2, 120 — every amount goes through the one damage funnel, so
    // prevention and replacement effects, deathtouch and lifelink apply, and
    // the funnel announces it.
    private void Resolve(Combat combat, bool isFirstStrike)
    {
        void Deal(object target, int amount, Permanent source) => DamageFunnel.Deal(
            target, amount, source: source, combat: true, events: _eventBus, firstStrike: isFirstStrike);

        // CR 510.2 — dealt at once: one lifelink gain per source (CR 119.9).
        using var simultaneous = DamageFunnel.Simultaneously();

        foreach (var attacker in combat.Attackers)
        {
            foreach (var blocker in attacker.Blockers)
            {
                if (blocker.AssignedDamage > 0) Deal(blocker.Creature, blocker.AssignedDamage, attacker.Creature);
            }

            int targetDamage = attacker.AssignedDamage - attacker.Blockers.Sum(b => b.AssignedDamage);
            object? attacked = (object?)attacker.TargetPlayer ?? attacker.TargetPlaneswalker;
            if (targetDamage > 0 && attacked != null) Deal(attacked, targetDamage, attacker.Creature);

            foreach (var blocker in attacker.Blockers)
            {
                var blockerPower = blocker.Creature.GetEffectivePower();
                if (blockerPower > 0) Deal(attacker.Creature, blockerPower, blocker.Creature);
            }
        }
    }
}
