using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Combat;

/// <summary>One assignment of combat damage: <see cref="Amount"/> from
/// <see cref="Source"/> to <see cref="Target"/> (a creature, a planeswalker or
/// a player).</summary>
public sealed record AssignedCombatDamage(Permanent Source, object Target, int Amount);

/// <summary>
/// #4125 — combat damage for one combat damage step, assigned before any of
/// it is dealt (CR 510.1, 510.2). Every attacking and blocking creature that
/// deals damage in the step has its damage assigned here, from the creatures
/// as they are at that moment. Then all of it is dealt at once. No creature's
/// damage is read after other combat damage of the same step was dealt (so
/// wither counters dealt to a blocker do not lower that blocker's damage).
/// </summary>
public static class CombatDamageAssignment
{
    /// <summary>One attacker in the step: the creature, what it attacks (a
    /// player or a planeswalker), and the creatures blocking it in the order
    /// they were declared (empty when unblocked).</summary>
    public sealed record AttackingCreature(Permanent Attacker, object Defending, IReadOnlyList<Permanent> Blockers, bool WasBlocked);

    /// <summary>
    /// Assigns the step's combat damage. <paramref name="dealsDamage"/> says
    /// whether a creature deals damage in this step (first strike, double
    /// strike, CR 510.4). <paramref name="defendingPlayer"/> is the player a
    /// trampler's excess goes to when it attacked that player.
    /// </summary>
    public static IReadOnlyList<AssignedCombatDamage> Assign(
        IReadOnlyList<AttackingCreature> attackers,
        Func<Permanent, bool> dealsDamage,
        Player defendingPlayer)
    {
        var result = new List<AssignedCombatDamage>();
        foreach (var a in attackers)
        {
            var attacker = a.Attacker;
            if (attacker.Zone != ZoneType.Battlefield) continue;

            if (dealsDamage(attacker))
                result.AddRange(AttackerDamage(a, defendingPlayer));

            // CR 510.1d — each blocking creature assigns its combat damage to
            // the attacker it blocks.
            foreach (var b in a.Blockers)
            {
                if (b.Zone != ZoneType.Battlefield || !dealsDamage(b)) continue;
                var power = b.GetEffectivePower();
                if (power > 0) result.Add(new AssignedCombatDamage(b, attacker, power));
            }
        }
        return result;
    }

    /// <summary>
    /// CR 510.1a-c, 702.19 — an attacker's damage. Unblocked: all of it to
    /// what it attacks. Blocked: all of it among the creatures still blocking
    /// it, each given lethal damage in turn (deathtouch: 1, CR 702.2c; damage
    /// already marked counts, CR 702.19b) before the next; what is left goes
    /// to the last of them, or with trample to the player or planeswalker it
    /// attacks. Blocked with no blocker left: none, or all of it with trample
    /// (CR 702.19e).
    /// </summary>
    private static IEnumerable<AssignedCombatDamage> AttackerDamage(AttackingCreature a, Player defendingPlayer)
    {
        var attacker = a.Attacker;
        var power = attacker.GetEffectivePower();
        if (power <= 0) yield break;
        var trample = CombatAbilities.HasTrample(attacker);
        var through = a.Defending is Permanent pw && pw.Zone == ZoneType.Battlefield && pw.IsEffectivePlaneswalker()
            ? (object)pw
            : a.Defending as Player ?? defendingPlayer;

        if (!a.WasBlocked)
        {
            if (a.Defending is Player p) yield return new AssignedCombatDamage(attacker, p, power);
            else if (a.Defending is Permanent target && target.Zone == ZoneType.Battlefield && target.IsEffectivePlaneswalker())
                yield return new AssignedCombatDamage(attacker, target, power);
            yield break;
        }

        var blockers = a.Blockers.Where(b => b.Zone == ZoneType.Battlefield).ToList();
        if (blockers.Count == 0)
        {
            if (trample) yield return new AssignedCombatDamage(attacker, through, power);
            yield break;
        }

        var deathtouch = CombatAbilities.HasDeathtouch(attacker);
        var remaining = power;
        for (var i = 0; i < blockers.Count && remaining > 0; i++)
        {
            var b = blockers[i];
            var last = i == blockers.Count - 1;
            var lethal = deathtouch ? 1 : Math.Max(1, b.GetEffectiveToughness() - b.MarkedDamage);
            // The last blocker takes the rest unless the attacker tramples;
            // an earlier one takes lethal, or all that is left when that is less.
            var amount = last && !trample ? remaining : Math.Min(lethal, remaining);
            yield return new AssignedCombatDamage(attacker, b, amount);
            remaining -= amount;
        }

        if (trample && remaining > 0)
            yield return new AssignedCombatDamage(attacker, through, remaining);
    }
}
