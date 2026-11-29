using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Combat;

using BlockPlan = Majik.Core.Players.Agents.BlockPlan;
using CombatPlan = Majik.Core.Players.Agents.CombatPlan;

/// <summary>
/// CR 508.1 / 509.1 — the legality of a whole attack or block declaration,
/// shared by every seat kind: the remote seat rejects an illegal declaration
/// before the engine sees it (the prompt stays open), and
/// <see cref="CombatFlow"/> checks every declaration it receives. A
/// declaration is illegal when it disobeys a restriction (CR 508.1c, 509.1b)
/// or does not obey as many requirements as it could (CR 508.1d, 509.1c).
/// Each check returns the reason a declaration is illegal, or null.
/// </summary>
public static class CombatDeclarationRules
{
    /// <summary>"This creature can't attack alone." (CR 506.5)</summary>
    public const string CantAttackAloneKeyword = "CantAttackAlone";

    /// <summary>"This creature can't block alone." (CR 506.5)</summary>
    public const string CantBlockAloneKeyword = "CantBlockAlone";

    /// <summary>Why <paramref name="creature"/> can't be declared as an
    /// attacker by <paramref name="active"/>, or null when it can.</summary>
    public static string? AttackerReason(Permanent creature, Player active, ContinuousEffectsService? effects)
    {
        if (!ReferenceEquals(creature.Controller, active)) return "you don't control it";
        if (creature.Zone != ZoneType.Battlefield) return "it is not on the battlefield";
        return BlockLegality.CanAttack(creature, out var reason, effects) ? null : reason;
    }

    /// <summary>CR 508.1c — an effect says <paramref name="creature"/> can't
    /// attack. The rest of <see cref="AttackerReason"/> (untapped, no
    /// summoning sickness, no defender) is what makes a creature eligible, so
    /// a declaration checked against an eligible list needs only this.</summary>
    public static bool ForbiddenToAttack(Permanent creature, ContinuousEffectsService? effects) =>
        (effects ?? creature.ActiveEffects)?.HasRestriction(creature, CombatRestriction.CannotAttack) == true;

    /// <summary>CR 508.1b — the players and planeswalkers
    /// <paramref name="active"/> may attack: each opponent still in the game,
    /// and each planeswalker an opponent controls.</summary>
    public static IReadOnlyList<object> LegalDefenders(Player active, IEnumerable<Player> players)
    {
        var validator = new CombatValidator();
        var result = new List<object>();
        foreach (var p in players)
        {
            if (!validator.CanAttackPlayer(p, active)) continue;
            result.Add(p);
            foreach (var pw in p.Zones.Battlefield.GetCards().OfType<Permanent>())
            {
                if (validator.CanAttackPlaneswalker(pw, active)) result.Add(pw);
            }
        }
        return result;
    }

    /// <summary>CR 508.1d — the creatures among <paramref name="eligible"/>
    /// that must attack ("attacks each combat if able"). A creature that would
    /// have to pay a cost to attack <paramref name="defender"/> is not
    /// required to (CR 508.1d).</summary>
    public static IReadOnlyList<Permanent> MustAttack(
        IReadOnlyList<Permanent> eligible, Player active, Player defender,
        ContinuousEffectsService? effects, AttackRestrictionRegistry? restrictions)
    {
        return eligible
            .Where(c => CombatAbilities.MustAttackEachCombat(c)
                && !ForbiddenToAttack(c, effects)
                && (restrictions?.MayAttack(c, defender) ?? true))
            .ToList();
    }

    /// <summary>
    /// Why the attack <paramref name="plan"/> is illegal, or null when it is
    /// legal (CR 508.1). Every attacker is one of <paramref name="eligible"/>,
    /// declared once and able to attack; it attacks a player or planeswalker
    /// <paramref name="active"/> may attack (CR 508.1b); a creature that can't
    /// attack alone has company (CR 506.5); and every creature that must attack
    /// does (CR 508.1d).
    /// </summary>
    public static string? ValidateAttacks(
        CombatPlan plan, IReadOnlyList<Permanent> eligible, Player active, Player defender,
        IEnumerable<Player> players, ContinuousEffectsService? effects, AttackRestrictionRegistry? restrictions)
    {
        var defenders = LegalDefenders(active, players);
        var seen = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        foreach (var d in plan.Attackers)
        {
            var c = d.Attacker;
            if (!seen.Add(c)) return $"{c.Name} is declared as an attacker more than once (CR 508.1a).";
            if (!eligible.Contains(c)) return $"{c.Name} can't attack (CR 508.1a).";
            if (ForbiddenToAttack(c, effects)) return $"{c.Name} can't attack: an effect says it can't attack (CR 508.1c).";
            if (!defenders.Contains(d.DefendingPlayerOrPlaneswalker))
                return $"{c.Name} can't attack {Name(d.DefendingPlayerOrPlaneswalker)} (CR 508.1b).";
        }
        if (plan.Attackers.Count == 1 && HasMarker(plan.Attackers[0].Attacker, CantAttackAloneKeyword))
            return $"{plan.Attackers[0].Attacker.Name} can't attack alone (CR 506.5, 508.1c).";
        var missing = MustAttack(eligible, active, defender, effects, restrictions)
            .Where(c => !seen.Contains(c))
            .ToList();
        if (missing.Count > 0)
            return $"{string.Join(", ", missing.Select(c => c.Name))} must attack if able (CR 508.1d).";
        return null;
    }

    /// <summary>CR 509.1a / 509.1b — for each creature in
    /// <paramref name="eligibleBlockers"/>, the attackers it may block. A
    /// blocker with no legal attacker is absent.</summary>
    public static IReadOnlyDictionary<Permanent, IReadOnlyList<Permanent>> LegalBlocks(
        IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, ContinuousEffectsService? effects)
    {
        var result = new Dictionary<Permanent, IReadOnlyList<Permanent>>(ReferenceEqualityComparer.Instance);
        foreach (var b in eligibleBlockers)
        {
            var legal = attackers.Where(a => BlockLegality.CanBlock(b, a, out _, effects)).ToList();
            if (legal.Count > 0) result[b] = legal;
        }
        return result;
    }

    /// <summary>CR 509.1b — the fewest creatures that may block
    /// <paramref name="attacker"/>: 2 for menace, N for "can't be blocked
    /// except by N or more creatures", else 1.</summary>
    public static int MinBlockers(Permanent attacker)
    {
        var n = CombatAbilities.HasMenace(attacker) ? 2 : 1;
        return Math.Max(n, CombatAbilities.GetMinBlockerRestriction(attacker) ?? 1);
    }

    /// <summary>
    /// Why the block <paramref name="plan"/> is illegal, or null when it is
    /// legal (CR 509.1). Every blocker is one of
    /// <paramref name="eligibleBlockers"/> and blocks one of
    /// <paramref name="attackers"/>, once (CR 509.1a); every pair obeys its
    /// restrictions, and each blocked attacker has as many blockers as it
    /// needs (CR 509.1b); a creature that can't block alone has company
    /// (CR 506.5); and every creature able to block an attacker that must be
    /// blocked by all able creatures does so (CR 509.1c).
    /// </summary>
    public static string? ValidateBlocks(
        BlockPlan plan, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
        ContinuousEffectsService? effects)
    {
        var seen = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        foreach (var d in plan.Blockers)
        {
            if (!seen.Add(d.Blocker))
                return $"{d.Blocker.Name} can block only one creature (CR 509.1a).";
            if (!eligibleBlockers.Contains(d.Blocker)) return $"{d.Blocker.Name} can't block (CR 509.1a).";
            if (!attackers.Contains(d.Attacker)) return $"{d.Attacker.Name} is not attacking (CR 509.1a).";
            if (!BlockLegality.CanBlock(d.Blocker, d.Attacker, out var why, effects))
                return $"{d.Blocker.Name} can't block {d.Attacker.Name}: {why} (CR 509.1b).";
        }
        foreach (var g in plan.Blockers.GroupBy(d => d.Attacker, ReferenceEqualityComparer.Instance))
        {
            var attacker = (Permanent)g.Key!;
            var need = MinBlockers(attacker);
            if (g.Count() < need)
                return $"{attacker.Name} can't be blocked except by {need} or more creatures (CR 509.1b).";
        }
        if (plan.Blockers.Count == 1 && HasMarker(plan.Blockers[0].Blocker, CantBlockAloneKeyword))
            return $"{plan.Blockers[0].Blocker.Name} can't block alone (CR 506.5, 509.1b).";
        foreach (var b in UnmetBlockRequirements(plan, attackers, eligibleBlockers, effects))
            return $"{b.Name} must block an attacker that all able creatures must block (CR 509.1c).";
        return null;
    }

    /// <summary>
    /// CR 509.1c — the creatures that could block an attacker that "must be
    /// blocked by all creatures able to block it" but do not block one. An
    /// attacker that needs more blockers than can block it imposes nothing
    /// (blocking it would break a restriction).
    /// </summary>
    private static IEnumerable<Permanent> UnmetBlockRequirements(
        BlockPlan plan, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
        ContinuousEffectsService? effects)
    {
        var lures = attackers.Where(CombatAbilities.MustBeBlockedByAllAble).ToList();
        if (lures.Count == 0) yield break;
        var able = new Dictionary<Permanent, List<Permanent>>(ReferenceEqualityComparer.Instance);
        foreach (var a in lures) able[a] = eligibleBlockers.Where(b => BlockLegality.CanBlock(b, a, out _, effects)).ToList();
        foreach (var b in eligibleBlockers)
        {
            var mine = lures.Where(a => able[a].Contains(b) && able[a].Count >= MinBlockers(a)).ToList();
            if (mine.Count == 0) continue;
            if (!plan.Blockers.Any(d => ReferenceEquals(d.Blocker, b) && mine.Contains(d.Attacker))) yield return b;
        }
    }

    /// <summary>
    /// The nearest legal attack to <paramref name="plan"/>, for a seat that
    /// declared an illegal one: illegal and repeated attackers are dropped, an
    /// attacker aimed at something it can't attack attacks
    /// <paramref name="defender"/>, a lone creature that can't attack alone
    /// stays home, and creatures that must attack are added.
    /// </summary>
    public static CombatPlan RepairAttacks(
        CombatPlan plan, IReadOnlyList<Permanent> eligible, Player active, Player defender,
        IEnumerable<Player> players, ContinuousEffectsService? effects, AttackRestrictionRegistry? restrictions)
    {
        var defenders = LegalDefenders(active, players);
        var seen = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        var kept = new List<Majik.Core.Players.Agents.AttackerDeclaration>();
        foreach (var d in plan.Attackers)
        {
            if (!eligible.Contains(d.Attacker) || ForbiddenToAttack(d.Attacker, effects)
                || !seen.Add(d.Attacker)) continue;
            kept.Add(defenders.Contains(d.DefendingPlayerOrPlaneswalker) ? d : d with { DefendingPlayerOrPlaneswalker = defender });
        }
        foreach (var c in MustAttack(eligible, active, defender, effects, restrictions))
        {
            if (seen.Add(c)) kept.Add(new Majik.Core.Players.Agents.AttackerDeclaration(c, defender));
        }
        if (kept.Count == 1 && HasMarker(kept[0].Attacker, CantAttackAloneKeyword)) kept.Clear();
        return new CombatPlan(kept);
    }

    /// <summary>
    /// The nearest legal block to <paramref name="plan"/>, for a seat that
    /// declared an illegal one: illegal pairs and second blocks by the same
    /// creature are dropped, creatures required to block a "must be blocked by
    /// all able" attacker are moved onto it, attackers left with too few
    /// blockers go unblocked, and a lone creature that can't block alone
    /// doesn't block.
    /// </summary>
    public static BlockPlan RepairBlocks(
        BlockPlan plan, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
        ContinuousEffectsService? effects)
    {
        var seen = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        var kept = new List<Majik.Core.Players.Agents.BlockerDeclaration>();
        foreach (var d in plan.Blockers)
        {
            if (!eligibleBlockers.Contains(d.Blocker) || !attackers.Contains(d.Attacker)
                || !BlockLegality.CanBlock(d.Blocker, d.Attacker, out _, effects) || !seen.Add(d.Blocker)) continue;
            kept.Add(d);
        }
        var partial = new BlockPlan(kept);
        foreach (var b in UnmetBlockRequirements(partial, attackers, eligibleBlockers, effects).ToList())
        {
            var lure = attackers.First(a => CombatAbilities.MustBeBlockedByAllAble(a)
                && BlockLegality.CanBlock(b, a, out _, effects));
            kept.RemoveAll(d => ReferenceEquals(d.Blocker, b));
            kept.Add(new Majik.Core.Players.Agents.BlockerDeclaration(b, lure));
        }
        foreach (var g in kept.GroupBy(d => d.Attacker, ReferenceEqualityComparer.Instance).ToList())
        {
            if (g.Count() < MinBlockers((Permanent)g.Key!)) kept.RemoveAll(d => ReferenceEquals(d.Attacker, g.Key));
        }
        if (kept.Count == 1 && HasMarker(kept[0].Blocker, CantBlockAloneKeyword)) kept.Clear();
        return new BlockPlan(kept);
    }

    /// <summary>Whether <paramref name="c"/> has the marker keyword, printed or granted.</summary>
    public static bool HasMarker(Permanent c, string keyword)
    {
        if (c.ActiveEffects != null) return c.ActiveEffects.Compute(c).Keywords.Contains(keyword);
        return c.Abilities.OfType<Majik.Core.Abilities.KeywordAbility>()
            .Any(k => string.Equals(k.Keyword, keyword, StringComparison.OrdinalIgnoreCase));
    }

    private static string Name(object o) => o switch
    {
        Player p => p.Name,
        ICard c => c.Name,
        _ => o.ToString() ?? "that",
    };
}

/// <summary>CR 508.1 / 509.1 — an attack or block declaration that breaks a
/// restriction or leaves a requirement unmet. Reported, never thrown.</summary>
public sealed class IllegalCombatDeclarationException(string message) : InvalidOperationException(message);