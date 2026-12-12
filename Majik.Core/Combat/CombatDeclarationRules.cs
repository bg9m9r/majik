using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Combat;

using AgentAttack = Majik.Core.Players.Agents.AttackerDeclaration;
using BlockPlan = Majik.Core.Players.Agents.BlockPlan;
using CombatPlan = Majik.Core.Players.Agents.CombatPlan;

/// <summary>
/// CR 508.1 / 509.1 — the legality of a whole attack or block declaration:
/// the restrictions and requirements behind <see cref="AttackRequest.Check"/>
/// and <see cref="BlockRequest.Check"/>, the one judge of a declaration
/// whatever kind of seat made it.
/// <para>
/// A declaration is legal when it disobeys no restriction (CR 508.1c,
/// 509.1b) and obeys the maximum number of requirements that any declaration
/// disobeying no restriction could obey (CR 508.1d, 509.1c). Requirements are
/// obeyed only as far as the restrictions allow: a lone creature that must
/// attack but can't attack alone stays home when nothing can attack beside
/// it, and a creature that can't block alone need not block a Lure-style
/// attacker when nothing else can block.
/// </para>
/// <para>
/// Restrictions known here. Attacks: the creature is eligible (CR 508.1a),
/// declared once, not under a "can't attack" effect, attacks a legal defender
/// (CR 508.1b) that no restriction between the two forbids (CR 802.3a), and
/// "can't attack alone" (CR 506.5). Blocks: the blocker is
/// eligible and each distinct attacker it blocks fits its capacity (CR 509.1a); each pair obeys
/// <see cref="BlockLegality.CanBlock"/>; each blocked attacker has at least
/// <see cref="MinBlockers"/> blockers; "can't block alone" (CR 506.5).
/// Requirements known here. Attacks: "attacks each combat if able" (one per
/// creature) and requirements about whom a creature attacks
/// (<see cref="AttackRequirement"/>, CR 802.3a); a creature that could obey one
/// only by paying a cost is not required to (CR 508.1d). Blocks: "all creatures able to block this creature
/// do so" and "this creature blocks each attacker if able" (CR 509.1c).
/// </para>
/// Each check returns the reason a declaration is illegal, or null.
/// </summary>
public static class CombatDeclarationRules
{
    /// <summary>"This creature can't attack alone." (CR 506.5)</summary>
    public const string CantAttackAloneKeyword = "CantAttackAlone";

    /// <summary>"This creature can't block alone." (CR 506.5)</summary>
    public const string CantBlockAloneKeyword = "CantBlockAlone";

    // ------------------------------------------------------------------
    // Attacks
    // ------------------------------------------------------------------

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
            if (validator.CanAttackPlayer(p, active)) result.Add(p);
            foreach (var permanent in p.Zones.Battlefield.GetCards().OfType<Permanent>())
            {
                if (permanent.IsBattle)
                {
                    if (Services.BattleProtection.Protector(permanent) is { } protector
                        && validator.CanAttackPlayer(protector, active)) result.Add(permanent);
                }
                else if (validator.CanAttackPlaneswalker(permanent, active)) result.Add(permanent);
            }
        }
        return result;
    }

    /// <summary>CR 508.1b, 802.3a — what among <paramref name="defenders"/>
    /// <paramref name="creature"/> may attack: all of them, less the ones a
    /// restriction between the two forbids.</summary>
    public static IReadOnlyList<object> DefendersFor(
        Permanent creature, IReadOnlyList<object> defenders, AttackRestrictionRegistry? restrictions) =>
        restrictions is null ? defenders : defenders.Where(d => !restrictions.Forbids(creature, d)).ToList();

    /// <summary>CR 508.1d — how many attack requirements
    /// <paramref name="creature"/> obeys by attacking
    /// <paramref name="defender"/>: its "attacks each combat if able", and each
    /// requirement about whom it attacks.</summary>
    public static int RequirementsObeyed(
        Permanent creature, object defender, AttackRestrictionRegistry? restrictions) =>
        (CombatAbilities.MustAttackEachCombat(creature) ? 1 : 0)
        + (restrictions?.RequirementsObeyed(creature, defender) ?? 0);

    /// <summary>CR 508.1d — a defender <paramref name="creature"/> may attack
    /// without paying a cost (no attack tax such as Ghostly Prison protects
    /// it), the first of those that obey the most requirements; null when every
    /// defender it may attack asks for a cost. With no such defender, 0
    /// requirements.</summary>
    private static (object? Defender, int Obeyed) BestFreeDefender(
        Permanent creature, IReadOnlyList<object> defenders, AttackRestrictionRegistry? restrictions)
    {
        object? best = null;
        var most = 0;
        foreach (var d in DefendersFor(creature, defenders, restrictions))
        {
            if (restrictions is not null && restrictions.CostToAttack(creature, d) > 0) continue;
            var obeyed = RequirementsObeyed(creature, d, restrictions);
            if (best is null || obeyed > most) (best, most) = (d, obeyed);
        }
        return (best, most);
    }

    /// <summary>CR 508.1d — the creatures among <paramref name="eligible"/>
    /// that have an attack requirement they can obey: not under a "can't
    /// attack" effect, and able to attack a defender that obeys it without
    /// paying a cost (a creature that could attack only by paying a cost is not
    /// required to, CR 508.1d).</summary>
    public static IReadOnlyList<Permanent> MustAttack(
        IReadOnlyList<Permanent> eligible, Player active, IEnumerable<Player> players,
        ContinuousEffectsService? effects, AttackRestrictionRegistry? restrictions)
    {
        var defenders = LegalDefenders(active, players);
        return eligible
            .Where(c => !ForbiddenToAttack(c, effects)
                && BestFreeDefender(c, defenders, restrictions).Obeyed > 0)
            .Distinct(ReferenceEqualityComparer.Instance).Cast<Permanent>()
            .ToList();
    }

    /// <summary>
    /// CR 508.1d — the most attack requirements a declaration that breaks no
    /// restriction can obey: each creature's best, added up, except that a
    /// lone required creature that can't attack alone (CR 506.5) obeys its
    /// requirements only if another creature can attack beside it without a
    /// cost.
    /// </summary>
    public static int MaxAttackRequirements(
        IReadOnlyList<Permanent> eligible, Player active, IEnumerable<Player> players,
        ContinuousEffectsService? effects, AttackRestrictionRegistry? restrictions)
    {
        var playerList = players as IReadOnlyCollection<Player> ?? players.ToList();
        var defenders = LegalDefenders(active, playerList);
        var must = MustAttack(eligible, active, playerList, effects, restrictions);
        if (must.Count == 1 && HasMarker(must[0], CantAttackAloneKeyword)
            && Companion(must[0], eligible, defenders, effects, restrictions) is null)
        {
            return 0;
        }
        return must.Sum(c => BestFreeDefender(c, defenders, restrictions).Obeyed);
    }

    /// <summary>Another creature that can attack beside
    /// <paramref name="lone"/> without a cost, and the defender it attacks.</summary>
    private static AgentAttack? Companion(
        Permanent lone, IReadOnlyList<Permanent> eligible, IReadOnlyList<object> defenders,
        ContinuousEffectsService? effects, AttackRestrictionRegistry? restrictions)
    {
        foreach (var c in eligible)
        {
            if (ReferenceEquals(c, lone) || ForbiddenToAttack(c, effects)) continue;
            if (BestFreeDefender(c, defenders, restrictions).Defender is { } d) return new AgentAttack(c, d);
        }
        return null;
    }

    /// <summary>
    /// Why the attack <paramref name="plan"/> is illegal, or null when it is
    /// legal (CR 508.1): it breaks no restriction (see the class summary), and
    /// it obeys as many requirements as
    /// <see cref="MaxAttackRequirements"/> allows (CR 508.1d).
    /// A declaration is judged through <see cref="AttackRequest.Check"/>, which
    /// also holds it to its costs.
    /// </summary>
    public static string? ValidateAttacks(
        CombatPlan plan, IReadOnlyList<Permanent> eligible, Player active,
        IEnumerable<Player> players, ContinuousEffectsService? effects, AttackRestrictionRegistry? restrictions)
    {
        var playerList = players as IReadOnlyCollection<Player> ?? players.ToList();
        if (AttackRestrictionBroken(plan, eligible, active, playerList, effects, restrictions) is { } broken) return broken;

        var obeyed = plan.Attackers.Sum(d => RequirementsObeyed(d.Attacker, d.DefendingPlayerOrPlaneswalker, restrictions));
        var max = MaxAttackRequirements(eligible, active, playerList, effects, restrictions);
        if (obeyed >= max) return null;

        var must = MustAttack(eligible, active, playerList, effects, restrictions);
        if (must.Count == 1 && HasMarker(must[0], CantAttackAloneKeyword))
            return $"{must[0].Name} must attack if able and can't attack alone: another creature must attack with it (CR 506.5, 508.1d).";
        var declared = new HashSet<Permanent>(plan.Attackers.Select(d => d.Attacker), ReferenceEqualityComparer.Instance);
        var missing = must.Where(c => !declared.Contains(c)).Select(c => c.Name).ToList();
        return missing.Count > 0
            ? $"{string.Join(", ", missing)} must attack if able (CR 508.1d)."
            : $"This attack obeys {obeyed} of the {max} attack requirements it can obey: " +
              $"{string.Join(", ", must.Select(c => c.Name))} must attack the player required if able (CR 508.1d, 802.3a).";
    }

    private static string? AttackRestrictionBroken(
        CombatPlan plan, IReadOnlyList<Permanent> eligible, Player active, IReadOnlyCollection<Player> players,
        ContinuousEffectsService? effects, AttackRestrictionRegistry? restrictions)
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
            if (restrictions?.Forbids(c, d.DefendingPlayerOrPlaneswalker) == true)
                return $"{c.Name} can't attack {Name(d.DefendingPlayerOrPlaneswalker)}: an effect says it can't (CR 508.1c, 802.3a).";
        }
        if (plan.Attackers.Count == 1 && HasMarker(plan.Attackers[0].Attacker, CantAttackAloneKeyword))
            return $"{plan.Attackers[0].Attacker.Name} can't attack alone (CR 506.5, 508.1c).";
        return null;
    }

    /// <summary>
    /// The nearest legal attack to <paramref name="plan"/>, for a seat whose
    /// declaration was illegal: illegal and repeated attackers are dropped, an
    /// attacker aimed at something it can't attack attacks the first thing it
    /// can, the creatures with requirements are added or sent where they obey
    /// the most without a cost, and a lone creature that can't attack alone
    /// gets a companion when it must attack and one can attack for free, or
    /// else stays home. The result always passes <see cref="ValidateAttacks"/>.
    /// </summary>
    public static CombatPlan RepairAttacks(
        CombatPlan plan, IReadOnlyList<Permanent> eligible, Player active,
        IEnumerable<Player> players, ContinuousEffectsService? effects, AttackRestrictionRegistry? restrictions)
    {
        var playerList = players as IReadOnlyCollection<Player> ?? players.ToList();
        var defenders = LegalDefenders(active, playerList);
        var must = MustAttack(eligible, active, playerList, effects, restrictions);
        var seen = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        var kept = new List<AgentAttack>();
        foreach (var d in plan.Attackers)
        {
            if (!eligible.Contains(d.Attacker) || ForbiddenToAttack(d.Attacker, effects)
                || !seen.Add(d.Attacker)) continue;
            var legal = DefendersFor(d.Attacker, defenders, restrictions);
            if (must.Contains(d.Attacker))
            {
                var (best, most) = BestFreeDefender(d.Attacker, defenders, restrictions);
                var obeys = legal.Contains(d.DefendingPlayerOrPlaneswalker)
                    && RequirementsObeyed(d.Attacker, d.DefendingPlayerOrPlaneswalker, restrictions) >= most;
                kept.Add(obeys ? d : d with { DefendingPlayerOrPlaneswalker = best! });
            }
            else if (legal.Contains(d.DefendingPlayerOrPlaneswalker)) kept.Add(d);
            else if (legal.Count > 0) kept.Add(d with { DefendingPlayerOrPlaneswalker = legal[0] });
        }
        foreach (var c in must)
        {
            if (seen.Add(c)) kept.Add(new AgentAttack(c, BestFreeDefender(c, defenders, restrictions).Defender!));
        }
        if (kept.Count == 1 && HasMarker(kept[0].Attacker, CantAttackAloneKeyword))
        {
            var lone = kept[0].Attacker;
            var companion = must.Contains(lone) ? Companion(lone, eligible, defenders, effects, restrictions) : null;
            if (companion != null) kept.Add(companion);
            else kept.Clear();
        }
        return new CombatPlan(kept);
    }

    // ------------------------------------------------------------------
    // Blocks
    // ------------------------------------------------------------------

    /// <summary>CR 509.1a — the creatures <paramref name="defender"/> can block
    /// with, as the game is now: untapped creatures they control that no effect
    /// says can't block. Read as the declare blockers step begins
    /// (<see cref="CombatFlow"/>), never earlier: a creature can arrive, leave,
    /// tap, untap or stop being a creature in the declare attackers step.</summary>
    public static IReadOnlyList<Permanent> EligibleBlockers(Player defender, ContinuousEffectsService? effects) =>
        defender.Zones.Battlefield.GetCards()
            .OfType<Permanent>()
            .Where(c => c.IsEffectivelyCreature() && !c.IsBattle && !c.IsTapped
                && (effects ?? c.ActiveEffects)?.HasRestriction(c, CombatRestriction.CannotBlock) != true)
            .ToList();

    /// <summary>CR 509.1a / 509.1b — for each creature in
    /// <paramref name="eligibleBlockers"/>, the attackers it may block (every
    /// restriction between the two obeyed). A blocker with no legal attacker
    /// is absent. Restrictions on the whole declaration (minimum blockers,
    /// "can't block alone") are not reflected here.</summary>
    public static IReadOnlyDictionary<Permanent, IReadOnlyList<Permanent>> LegalBlocks(
        IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, ContinuousEffectsService? effects)
    {
        var result = new Dictionary<Permanent, IReadOnlyList<Permanent>>(ReferenceEqualityComparer.Instance);
        foreach (var b in eligibleBlockers.Distinct(ReferenceEqualityComparer.Instance).Cast<Permanent>())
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

    /// <summary>CR 509.1c — the largest number of requirements obeyed by free, legal blocks.</summary>
    public static int MaxBlockRequirements(
        IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, ContinuousEffectsService? effects,
        Func<Permanent, Permanent, bool>? taxed = null) =>
        new BlockBoard(attackers, eligibleBlockers, effects, taxed).Maximum;

    internal static int CountedMaxBlockRequirements(
        IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, BlockSearchWork work) =>
        new BlockBoard(attackers, eligibleBlockers, null, null, work).Maximum;

    /// <summary>CR 509.1b–c — why the declaration is illegal, or null.</summary>
    public static string? ValidateBlocks(
        BlockPlan plan, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
        ContinuousEffectsService? effects, Func<Permanent, Permanent, bool>? taxed = null) =>
        new BlockBoard(attackers, eligibleBlockers, effects, taxed).Check(plan);

    /// <summary>CR 509.1b–c — repair a declaration, retaining preferred legal pairs in order.</summary>
    public static BlockPlan RepairBlocks(
        BlockPlan plan, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
        ContinuousEffectsService? effects, Func<Permanent, Permanent, bool>? taxed = null) =>
        new BlockBoard(attackers, eligibleBlockers, effects, taxed).Repair(plan);

    internal const int ExactMultiBlockerLures = 10;

    /// <summary>#3794 — count work on large boards without a clock.</summary>
    internal sealed class BlockSearchWork
    {
        public long Matchings { get; set; }
        public long Steps { get; set; }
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
