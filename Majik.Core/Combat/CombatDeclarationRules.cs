using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Combat;

using AgentAttack = Majik.Core.Players.Agents.AttackerDeclaration;
using AgentBlock = Majik.Core.Players.Agents.BlockerDeclaration;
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
/// eligible and blocks one attacking creature once (CR 509.1a); the pair obeys
/// <see cref="BlockLegality.CanBlock"/>; each blocked attacker has at least
/// <see cref="MinBlockers"/> blockers; "can't block alone" (CR 506.5).
/// Requirements known here. Attacks: "attacks each combat if able" (one per
/// creature) and requirements about whom a creature attacks
/// (<see cref="AttackRequirement"/>, CR 802.3a); a creature that could obey one
/// only by paying a cost is not required to (CR 508.1d). Blocks: "all creatures able to block this creature
/// do so" (one per pair; a blocker obeys at most one).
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

    /// <summary>
    /// CR 509.1c — the most block requirements a declaration that breaks no
    /// restriction can obey. Each creature able to block an attacker that
    /// "must be blocked by all creatures able to block it" has a requirement
    /// to block it, and can obey at most one; an attacker with too few able
    /// blockers for its minimum can't be blocked at all, and a lone blocker
    /// that can't block alone needs another creature to block beside it.
    /// </summary>
    public static int MaxBlockRequirements(
        IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, ContinuousEffectsService? effects,
        Func<Permanent, Permanent, bool>? taxed = null) =>
        BestLureChoice(new BlockBoard(attackers, eligibleBlockers, effects, taxed), null).Count;

    /// <summary><see cref="MaxBlockRequirements"/> for untaxed blocks, with the
    /// search's work counted into <paramref name="work"/>, for tests (#3794).</summary>
    internal static int CountedMaxBlockRequirements(
        IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, BlockSearchWork work) =>
        BestLureChoice(new BlockBoard(attackers, eligibleBlockers, null, null, work), null).Count;

    /// <summary>
    /// Why the block <paramref name="plan"/> is illegal, or null when it is
    /// legal (CR 509.1): it breaks no restriction (see the class summary), and
    /// it obeys <see cref="MaxBlockRequirements"/> requirements (CR 509.1c).
    /// </summary>
    public static string? ValidateBlocks(
        BlockPlan plan, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
        ContinuousEffectsService? effects, Func<Permanent, Permanent, bool>? taxed = null)
    {
        if (BlockRestrictionBroken(plan, attackers, eligibleBlockers, effects) is { } broken) return broken;
        var board = new BlockBoard(attackers, eligibleBlockers, effects, taxed);
        var obeyed = board.Obeyed(plan);
        var max = BestLureChoice(board, null).Count;
        if (obeyed >= max) return null;

        var idle = board.LureAble.Keys
            .Where(b => !plan.Blockers.Any(d => ReferenceEquals(d.Blocker, b) && board.IsLure(d.Attacker)))
            .Select(b => b.Name)
            .ToList();
        var lures = string.Join(", ", board.Lures.Select(a => a.Name));
        return $"All creatures able to block {lures} must do so as far as the rules allow: a legal declaration has {max} " +
               $"such block{(max == 1 ? "" : "s")}, this one has {obeyed} (not blocking: {string.Join(", ", idle)}) (CR 509.1c).";
    }

    private static string? BlockRestrictionBroken(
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
        return null;
    }

    /// <summary>
    /// The nearest legal block to <paramref name="plan"/>, for a seat whose
    /// declaration was illegal: illegal pairs and second blocks by the same
    /// creature are dropped, attackers left with too few blockers go
    /// unblocked, and a lone creature that can't block alone doesn't block.
    /// If that still obeys too few requirements, the creatures able to block
    /// Lure-style attackers are put on them (keeping the seat's own choice of
    /// which one where it can), with a companion block for a lone blocker that
    /// can't block alone. The result always passes <see cref="ValidateBlocks"/>.
    /// </summary>
    public static BlockPlan RepairBlocks(
        BlockPlan plan, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
        ContinuousEffectsService? effects, Func<Permanent, Permanent, bool>? taxed = null)
    {
        var board = new BlockBoard(attackers, eligibleBlockers, effects, taxed);
        var seen = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        var kept = new List<AgentBlock>();
        foreach (var d in plan.Blockers)
        {
            if (!board.CanBlock(d.Blocker, d.Attacker) || !seen.Add(d.Blocker)) continue;
            kept.Add(d);
        }
        var trimmed = Settle(kept, board, mustKeepObeyed: false);
        if (ValidateBlocks(trimmed, attackers, eligibleBlockers, effects, taxed) is null) return trimmed;

        var built = Build(board, kept);
        if (ValidateBlocks(built, attackers, eligibleBlockers, effects, taxed) is null) return built;
        // Not expected: the seat's choices could not be kept. Build from nothing.
        return Build(board, new List<AgentBlock>());
    }

    /// <summary>Drops the groups under their attacker's minimum, then a lone
    /// blocker that can't block alone (adding a companion instead when the
    /// lone block obeys a requirement and <paramref name="mustKeepObeyed"/>).</summary>
    private static BlockPlan Settle(List<AgentBlock> decls, BlockBoard board, bool mustKeepObeyed)
    {
        var result = decls.ToList();
        foreach (var g in result.GroupBy(d => d.Attacker, ReferenceEqualityComparer.Instance).ToList())
        {
            if (g.Count() < MinBlockers((Permanent)g.Key!)) result.RemoveAll(d => ReferenceEquals(d.Attacker, g.Key));
        }
        if (result.Count == 1 && HasMarker(result[0].Blocker, CantBlockAloneKeyword))
        {
            var lone = result[0];
            var companions = mustKeepObeyed && board.IsLure(lone.Attacker) ? board.CompanionBlock(lone.Blocker) : null;
            if (companions != null) result.AddRange(companions);
            else result.Clear();
        }
        return new BlockPlan(result);
    }

    /// <summary>A declaration obeying the most requirements, keeping as much of
    /// <paramref name="preferred"/> as it can.</summary>
    private static BlockPlan Build(BlockBoard board, List<AgentBlock> preferred)
    {
        var choice = BestLureChoice(board, preferred);
        var assignment = board.Assign(choice.Lures, preferred);
        var decls = assignment.Select(kv => new AgentBlock(kv.Key, kv.Value)).ToList();
        // Keep the seat's blocks on attackers that impose no requirement, by
        // creatures not needed on a Lure-style attacker.
        foreach (var d in preferred)
        {
            if (assignment.ContainsKey(d.Blocker) || board.IsLure(d.Attacker)) continue;
            decls.Add(d);
        }
        return Settle(decls, board, mustKeepObeyed: true);
    }

    private readonly record struct LureChoice(IReadOnlyList<Permanent> Lures, int Count);

    /// <summary>
    /// CR 509.1c — the set of Lure-style attackers to block that obeys the most
    /// requirements without breaking a restriction. For a set S, every
    /// creature able to block some attacker in S can be put on one, provided
    /// each attacker in S can get its minimum number of distinct blockers (a
    /// matching); the count is the number of those creatures, or 0 when it is
    /// a single creature that can't block alone with no companion block
    /// available. Ties prefer the set that keeps most of
    /// <paramref name="preferred"/>.
    /// <para>
    /// Attackers that one blocker can block (minimum 1) need no search: adding
    /// one to a feasible set either keeps it feasible or adds no creature, since
    /// a failed matching means every creature able to block it already blocks
    /// another attacker in the set. They are added greedily to each candidate
    /// set, so only attackers needing several blockers (menace, "can't be
    /// blocked except by N or more") are searched: every subset of up to
    /// <see cref="ExactMultiBlockerLures"/> of them, and beyond that a greedy
    /// chain that adds the one bringing the most creatures each step. The chain
    /// is a heuristic, not exact: on such a board it can miss the set that
    /// obeys the most requirements (#3774).
    /// </para>
    /// </summary>
    private static LureChoice BestLureChoice(BlockBoard board, List<AgentBlock>? preferred)
    {
        bool Preferred(Permanent a) => preferred?.Any(d => ReferenceEquals(d.Attacker, a)) == true;
        // An attacker with fewer able blockers than its minimum can never be blocked.
        var able = board.Lures.Where(a => board.AbleCount(a) >= Math.Max(1, MinBlockers(a))).ToList();
        var multi = able.Where(a => MinBlockers(a) > 1).OrderBy(a => Preferred(a) ? 0 : 1).ToList();
        var single = able.Where(a => MinBlockers(a) <= 1).OrderBy(a => Preferred(a) ? 0 : 1).ToList();

        var best = new LureChoice(Array.Empty<Permanent>(), 0);
        var bestKept = -1;
        foreach (var core in Candidates(board, multi))
        {
            if (core.Count > 0 && !board.Feasible(core)) continue;
            var set = new List<Permanent>(core);
            foreach (var a in single)
            {
                set.Add(a);
                if (!board.Feasible(set)) set.RemoveAt(set.Count - 1);
            }
            var count = board.CountFor(set);
            if (count < 0) continue;
            var kept = preferred?.Count(d => set.Contains(d.Attacker) && board.CanBlock(d.Blocker, d.Attacker)) ?? 0;
            if (count > best.Count || (count == best.Count && kept > bestKept))
            {
                best = new LureChoice(set, count);
                bestKept = kept;
            }
        }
        return best;
    }

    /// <summary>Above this many Lure-style attackers needing several blockers,
    /// <see cref="BestLureChoice"/> searches a greedy chain (a heuristic, #3774)
    /// instead of every subset.</summary>
    internal const int ExactMultiBlockerLures = 10;

    private static IEnumerable<List<Permanent>> Candidates(BlockBoard board, List<Permanent> multi)
    {
        if (multi.Count <= ExactMultiBlockerLures)
        {
            for (var mask = 0; mask < 1 << multi.Count; mask++)
            {
                var set = new List<Permanent>();
                for (var i = 0; i < multi.Count; i++)
                    if ((mask & (1 << i)) != 0) set.Add(multi[i]);
                yield return set;
            }
            yield break;
        }
        var chain = new List<Permanent>();
        yield return new List<Permanent>(chain);
        var left = new List<Permanent>(multi);
        while (left.Count > 0)
        {
            Permanent? pick = null;
            var most = -1;
            foreach (var a in left)
            {
                chain.Add(a);
                var users = board.Feasible(chain) ? board.Users(chain) : -1;
                chain.RemoveAt(chain.Count - 1);
                if (users > most) { most = users; pick = a; }
            }
            if (pick is null || most < 0) yield break;
            chain.Add(pick);
            left.Remove(pick);
            yield return new List<Permanent>(chain);
        }
    }

    /// <summary>#3794 — what the search for the most requirements did, counted
    /// so that a test can hold it to a bound without a clock.</summary>
    internal sealed class BlockSearchWork
    {
        /// <summary>Sets of Lure-style attackers matched against the blockers.</summary>
        public long Matchings { get; set; }

        /// <summary>Blockers tried for an attacker while matching.</summary>
        public long Steps { get; set; }
    }

    /// <summary>The legal pairs of one declare-blockers step.</summary>
    private sealed class BlockBoard
    {
        private readonly IReadOnlyDictionary<Permanent, IReadOnlyList<Permanent>> _legal;
        private readonly IReadOnlyList<Permanent> _attackers;
        private readonly Func<Permanent, Permanent, bool>? _taxed;
        private readonly BlockSearchWork? _work;

        public BlockBoard(IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
            ContinuousEffectsService? effects, Func<Permanent, Permanent, bool>? taxed, BlockSearchWork? work = null)
        {
            _work = work;
            _attackers = attackers;
            _taxed = taxed;
            _legal = LegalBlocks(attackers, eligibleBlockers, effects);
            Lures = attackers.Where(CombatAbilities.MustBeBlockedByAllAble)
                .Distinct(ReferenceEqualityComparer.Instance).Cast<Permanent>().ToList();
            var lureAble = new Dictionary<Permanent, IReadOnlyList<Permanent>>(ReferenceEqualityComparer.Instance);
            foreach (var (b, legal) in _legal)
            {
                var mine = legal.Where(a => IsLure(a) && !Taxed(b, a)).ToList();
                if (mine.Count > 0) lureAble[b] = mine;
            }
            LureAble = lureAble;
        }

        /// <summary>The attackers all able creatures must block.</summary>
        public IReadOnlyList<Permanent> Lures { get; }

        /// <summary>Each creature able to block a Lure-style attacker, and those it can block.</summary>
        public IReadOnlyDictionary<Permanent, IReadOnlyList<Permanent>> LureAble { get; }

        public bool IsLure(Permanent attacker) => Lures.Contains(attacker);

        public bool CanBlock(Permanent blocker, Permanent attacker) =>
            _legal.TryGetValue(blocker, out var legal) && legal.Contains(attacker);

        private bool Taxed(Permanent blocker, Permanent attacker) => _taxed?.Invoke(blocker, attacker) == true;

        /// <summary>The requirements <paramref name="plan"/> obeys: blockers
        /// blocking a Lure-style attacker they are required to block.</summary>
        public int Obeyed(BlockPlan plan) =>
            plan.Blockers.Count(d =>
                IsLure(d.Attacker) && CanBlock(d.Blocker, d.Attacker) && !Taxed(d.Blocker, d.Attacker));

        /// <summary>How many creatures are able to block <paramref name="attacker"/>.</summary>
        public int AbleCount(Permanent attacker) => AbleFor(attacker).Count;

        private readonly Dictionary<Permanent, List<Permanent>> _ableFor = new(ReferenceEqualityComparer.Instance);

        /// <summary>The creatures able to block <paramref name="attacker"/>.</summary>
        private List<Permanent> AbleFor(Permanent attacker)
        {
            if (!_ableFor.TryGetValue(attacker, out var able))
            {
                able = LureAble.Where(kv => kv.Value.Contains(attacker)).Select(kv => kv.Key).ToList();
                _ableFor[attacker] = able;
            }
            return able;
        }

        /// <summary>Whether every attacker in <paramref name="set"/> can get its
        /// minimum number of distinct blockers.</summary>
        public bool Feasible(IReadOnlyList<Permanent> set) => Core(set, null) != null;

        /// <summary>How many creatures are able to block an attacker in <paramref name="set"/>.</summary>
        public int Users(IReadOnlyList<Permanent> set) => LureAble.Count(kv => kv.Value.Any(set.Contains));

        /// <summary>The requirements obeyed by blocking exactly the Lure-style
        /// attackers in <paramref name="set"/>, or -1 when their minimums can't
        /// all be met.</summary>
        public int CountFor(IReadOnlyList<Permanent> set)
        {
            if (set.Count == 0) return 0;
            if (Core(set, null) == null) return -1;
            var users = LureAble.Where(kv => kv.Value.Any(set.Contains)).Select(kv => kv.Key).ToList();
            if (users.Count == 1 && HasMarker(users[0], CantBlockAloneKeyword) && CompanionBlock(users[0]) == null)
                return 0;
            return users.Count;
        }

        /// <summary>Each attacker in <paramref name="set"/> gets its minimum
        /// number of distinct able blockers (bipartite matching on attacker
        /// slots), preferring the blockers <paramref name="preferred"/> put on
        /// it; null when impossible.</summary>
        private Dictionary<Permanent, Permanent>? Core(IReadOnlyList<Permanent> set, List<AgentBlock>? preferred)
        {
            if (_work is not null) _work.Matchings++;
            var slots = set.SelectMany(a => Enumerable.Repeat(a, MinBlockers(a))).ToList();
            var holder = new Dictionary<Permanent, int>(ReferenceEqualityComparer.Instance); // blocker -> slot
            var slotHolder = new Permanent?[slots.Count];
            for (var s = 0; s < slots.Count; s++)
            {
                if (!Augment(s, new HashSet<Permanent>(ReferenceEqualityComparer.Instance))) return null;
            }
            var result = new Dictionary<Permanent, Permanent>(ReferenceEqualityComparer.Instance);
            foreach (var (b, s) in holder) result[b] = slots[s];
            return result;

            IEnumerable<Permanent> Candidates(Permanent attacker) =>
                preferred is null
                    ? AbleFor(attacker)
                    : AbleFor(attacker).OrderBy(b => preferred.Any(d => ReferenceEquals(d.Blocker, b) && ReferenceEquals(d.Attacker, attacker)) ? 0 : 1);

            bool Augment(int s, HashSet<Permanent> visited)
            {
                foreach (var b in Candidates(slots[s]))
                {
                    if (_work is not null) _work.Steps++;
                    if (!visited.Add(b)) continue;
                    if (!holder.TryGetValue(b, out var other) || Augment(other, visited))
                    {
                        holder[b] = s;
                        slotHolder[s] = b;
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>Every creature able to block an attacker in
        /// <paramref name="set"/> put on one: the minimums first, then the
        /// rest on the attacker <paramref name="preferred"/> chose where that is
        /// in the set.</summary>
        public Dictionary<Permanent, Permanent> Assign(IReadOnlyList<Permanent> set, List<AgentBlock> preferred)
        {
            if (set.Count == 0) return new Dictionary<Permanent, Permanent>(ReferenceEqualityComparer.Instance);
            var result = Core(set, preferred) ?? new Dictionary<Permanent, Permanent>(ReferenceEqualityComparer.Instance);
            foreach (var (b, able) in LureAble)
            {
                if (result.ContainsKey(b)) continue;
                var options = able.Where(set.Contains).ToList();
                if (options.Count == 0) continue;
                var mine = preferred.FirstOrDefault(d => ReferenceEquals(d.Blocker, b) && options.Contains(d.Attacker));
                result[b] = mine?.Attacker ?? options[0];
            }
            return result;
        }

        /// <summary>CR 506.5 — blocks by other creatures on an attacker that
        /// imposes no requirement, enough for its minimum, so that
        /// <paramref name="lone"/> doesn't block alone; null when none.</summary>
        public IReadOnlyList<AgentBlock>? CompanionBlock(Permanent lone)
        {
            foreach (var a in _attackers)
            {
                if (IsLure(a)) continue;
                var able = _legal.Where(kv => !ReferenceEquals(kv.Key, lone) && kv.Value.Contains(a) && !Taxed(kv.Key, a))
                    .Select(kv => kv.Key).ToList();
                var need = MinBlockers(a);
                if (able.Count >= need)
                    return able.Take(need).Select(b => new AgentBlock(b, a)).ToList();
            }
            return null;
        }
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
