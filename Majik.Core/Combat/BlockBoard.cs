using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;

namespace Majik.Core.Combat;

/// <summary>The indexed pairs and restrictions of one declare-blockers offer (CR 509.1).</summary>
internal sealed class BlockBoard
{
    internal sealed record Option(Permanent Blocker, IReadOnlyList<Permanent> Attackers,
        int Capacity, bool CantBlockAlone, int EachAttackerRequirements);
    private readonly record struct Pair(int Blocker, int Attacker, int Weight, bool Taxed);
    private readonly record struct Choice(IReadOnlyList<Pair> Pairs, int Count, int Kept);

    private readonly IReadOnlyList<Permanent> _attackers;
    private readonly int[] _minimums;
    private readonly HashSet<Permanent> _eligible;
    private readonly Dictionary<(Permanent, Permanent), Pair> _pairs = new();
    private readonly ContinuousEffectsService? _effects;
    private readonly CombatDeclarationRules.BlockSearchWork? _work;
    private BlockPlan? _default;
    private int? _maximum;

    public BlockBoard(IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> blockers,
        ContinuousEffectsService? effects, Func<Permanent, Permanent, bool>? taxed,
        CombatDeclarationRules.BlockSearchWork? work = null, Players.Player? defender = null)
    {
        _effects = effects;
        _work = work;
        _attackers = attackers.Distinct().ToArray();
        _minimums = _attackers.Select(CombatDeclarationRules.MinBlockers).ToArray();
        var lures = _attackers.Select(CombatAbilities.MustBeBlockedByAllAble).ToArray();
        _eligible = new HashSet<Permanent>(ReferenceEqualityComparer.Instance);
        foreach (var blocker in blockers)
        {
            if (defender is not null && !ReferenceEquals(blocker.Controller ?? blocker.Owner, defender)) continue;
            if (!_eligible.Add(blocker)) continue;
            var fx = effects ?? blocker.ActiveEffects;
            var required = fx?.BlockEachAttackerRequirements(blocker) ?? 0;
            var legal = new List<Permanent>();
            for (var a = 0; a < _attackers.Count; a++)
            {
                var attacker = _attackers[a];
                if (!BlockLegality.CanBlock(blocker, attacker, out _, effects)) continue;
                legal.Add(attacker);
                _pairs.Add((blocker, attacker), new Pair(Options.Count, a, required + (lures[a] ? 1 : 0),
                    taxed?.Invoke(blocker, attacker) == true));
            }
            if (legal.Count == 0) continue;
            var capacity = (int)Math.Min(fx is null ? 1 : fx.BlockingCapacity(blocker) ?? legal.Count, legal.Count);
            Options.Add(new Option(blocker, legal, capacity,
                CombatDeclarationRules.HasMarker(blocker, CombatDeclarationRules.CantBlockAloneKeyword), required));
        }
    }

    public List<Option> Options { get; } = new();
    public int Maximum => _maximum ??= Default.Blockers.Sum(d => Weight(d.Blocker, d.Attacker));
    public BlockPlan Default => _default ??= _pairs.Values.Any(p => p.Weight > 0 && !p.Taxed) ? Build([]) : BlockPlan.None;

    public int Weight(Permanent blocker, Permanent attacker) => _pairs[(blocker, attacker)].Weight;
    public bool Taxed(Permanent blocker, Permanent attacker) => _pairs[(blocker, attacker)].Taxed;

    // A registered cost may depend on game state outside the layer generation.
    public bool TaxesMatch(AttackRestrictionRegistry costs)
    {
        foreach (var ((blocker, attacker), pair) in _pairs)
            if (costs.IsTaxed(blocker, attacker) != pair.Taxed) return false;
        return true;
    }

    public string? Check(BlockPlan plan)
    {
        if (BlockRestrictionBroken(plan, out var obeyed) is { } broken) return broken;
        var maximum = Maximum;
        if (obeyed >= maximum) return null;

        var names = string.Join(", ", _pairs.Where(kv => kv.Value.Weight > 0 && !kv.Value.Taxed)
            .Select(kv => kv.Key.Item1.Name).Distinct());
        return $"This block declaration obeys {obeyed} of {maximum} requirements: {names} must block as able (CR 509.1c).";
    }

    private string? BlockRestrictionBroken(BlockPlan plan, out int obeyed)
    {
        obeyed = 0;
        if (plan.Blockers.Count == 0) return null;
        var seen = new HashSet<Pair>();
        var blockers = new Dictionary<int, int>();
        var attackers = new Dictionary<int, int>();
        foreach (var (blocker, attacker) in plan.Blockers)
        {
            if (!_pairs.TryGetValue((blocker, attacker), out var pair))
            {
                if (!_eligible.Contains(blocker)) return $"{blocker.Name} can't block because it is not an eligible blocker (CR 509.1a).";
                if (!_attackers.Contains(attacker)) return $"{attacker.Name} is not attacking this seat (not an attacking creature for this declaration, CR 509.1a).";
                if (!BlockLegality.CanBlock(blocker, attacker, out var why, _effects))
                    return $"{blocker.Name} can't block {attacker.Name}: {why} (CR 509.1b).";
                return $"{blocker.Name} can't block because it is not an eligible blocker (CR 509.1a).";
            }
            if (!seen.Add(pair)) return $"{blocker.Name} blocks {attacker.Name} more than once (CR 509.1a).";
            var count = blockers.GetValueOrDefault(pair.Blocker) + 1;
            blockers[pair.Blocker] = count;
            var capacity = Options[pair.Blocker].Capacity;
            if (count > capacity)
                return $"{blocker.Name} can block at most {capacity} attacker{(capacity == 1 ? "" : "s")} (CR 509.1a).";
            if (_minimums[pair.Attacker] > 1)
                attackers[pair.Attacker] = attackers.GetValueOrDefault(pair.Attacker) + 1;
            obeyed += pair.Weight;
        }
        foreach (var (a, count) in attackers)
            if (count < _minimums[a])
                return $"{_attackers[a].Name} can't be blocked except by {_minimums[a]} or more creatures (CR 509.1b).";
        var lone = seen.First().Blocker;
        return blockers.Count == 1 && Options[lone].CantBlockAlone
            ? $"{Options[lone].Blocker.Name} can't block alone (CR 506.5, 509.1b)." : null;
    }

    public BlockPlan Repair(BlockPlan plan)
    {
        if (Check(plan) is null) return plan;
        var preferred = plan.Blockers
            .Where(d => _pairs.ContainsKey((d.Blocker, d.Attacker)))
            .Select(d => _pairs[(d.Blocker, d.Attacker)]).Distinct().ToArray();
        if (preferred.Length == 0) return Default;
        var repaired = Build(preferred);
        // A different greedy chain beyond the exact budget can miss the free witness (#3774).
        return Check(repaired) is null ? repaired : Default;
    }

    private BlockPlan Build(Pair[] preferred)
    {
        var preferredSet = preferred.ToHashSet();
        var available = preferred.Concat(_pairs.Values.Where(p => !p.Taxed && !preferredSet.Contains(p))).ToArray();
        var multi = available.Where(p => _minimums[p.Attacker] > 1)
            .GroupBy(p => p.Attacker)
            .Where(g => g.Count() >= _minimums[g.Key])
            .ToArray();
        var candidates = multi.Where(g => g.Any(p => p.Weight > 0)).Select(g => g.Key).ToArray();
        var best = Evaluate([]);
        // Ignoring the lower quotas bounds what any remaining matching can achieve.
        var upper = available.GroupBy(p => p.Blocker)
            .Sum(g => g.Select(p => p.Weight).OrderDescending().Take(Options[g.Key].Capacity).Sum());
        bool CanImprove() => best.Count < upper || best.Kept < preferred.Length;
        if (candidates.Length <= CombatDeclarationRules.ExactMultiBlockerLures)
        {
            for (var mask = 1; mask < 1 << candidates.Length && CanImprove(); mask++)
                KeepBest(Evaluate(candidates.Where((_, i) => (mask & (1 << i)) != 0).ToArray()));
        }
        else
        {
            // The established bounded search for many competing quota attackers (#3774).
            var chosen = new List<int>();
            var remaining = candidates.ToList();
            while (remaining.Count > 0 && CanImprove())
            {
                int next = -1;
                Choice winner = default;
                foreach (var attacker in remaining)
                {
                    var option = Evaluate([.. chosen, attacker]);
                    if (option.Pairs is null || (next >= 0 && !Better(option, winner))) continue;
                    (next, winner) = (attacker, option);
                    if (winner.Count == upper && winner.Kept == preferred.Length) break;
                }
                if (next < 0) break;
                chosen.Add(next);
                remaining.Remove(next);
                KeepBest(winner);
            }
        }

        if (best.Pairs.Count == 0) return BlockPlan.None;
        var selected = best.Pairs.ToHashSet();
        return new BlockPlan(preferred.Where(selected.Contains).Concat(best.Pairs.Where(p => !preferredSet.Contains(p)))
            .Select(p => new BlockerDeclaration(Options[p.Blocker].Blocker, _attackers[p.Attacker])).ToArray());

        void KeepBest(Choice trial)
        {
            if (trial.Pairs is not null && Better(trial, best)) best = trial;
        }

        Choice Evaluate(int[] quotas)
        {
            var quota = quotas.ToHashSet();
            var allowed = available.Where(p => _minimums[p.Attacker] == 1 || quota.Contains(p.Attacker)).ToArray();
            var result = Match(allowed, quotas);
            if (result is null) return default;
            if (result.Count > 0 && Options[result[0].Blocker].CantBlockAlone)
            {
                var lone = result[0].Blocker;
                if (result.All(p => p.Blocker == lone))
                {
                    var witnesses = allowed.Where(p => p.Blocker != lone).Take(1).ToArray();
                    if (witnesses.Length == 0)
                    {
                        // A single additional quota group can supply the distinct companion.
                        var companion = new Choice([], 0, 0);
                        foreach (var group in multi.Where(g => !quota.Contains(g.Key)))
                        {
                            var withGroup = Match([.. allowed, .. group], [.. quotas, group.Key]);
                            if (withGroup is null) continue;
                            var choice = Rate(withGroup);
                            if (Better(choice, companion)) companion = choice;
                        }
                        return companion;
                    }
                    result.Add(witnesses[0]);
                }
            }

            // Preserve submitted voluntary groups that fit beside the witness.
            var counts = new int[Options.Count];
            foreach (var pair in result) counts[pair.Blocker]++;
            foreach (var g in preferred.Where(p => _minimums[p.Attacker] > 1 && !quota.Contains(p.Attacker)).GroupBy(p => p.Attacker))
            {
                var extra = g.Where(p => counts[p.Blocker] < Options[p.Blocker].Capacity).ToArray();
                if (extra.Length < _minimums[g.Key]) continue;
                result.AddRange(extra);
                foreach (var p in extra) counts[p.Blocker]++;
            }
            return Rate(result);
        }

        List<Pair>? Match(Pair[] allowed, int[] quotas)
        {
            if (_work is not null) _work.Matchings++;
            if (quotas.Length == 0)
            {
                if (_work is not null) _work.Steps += allowed.Length;
                return allowed.Where(p => p.Weight > 0 || preferredSet.Contains(p)).GroupBy(p => p.Blocker)
                    .SelectMany(g => g.OrderByDescending(p => p.Weight).ThenByDescending(preferredSet.Contains)
                        .Take(Options[g.Key].Capacity)).ToList();
            }

            var flow = new BlockMatching(Options.Select(o => o.Capacity).ToArray(), _attackers.Count, _work);
            var priorities = preferred.Length + 1L;
            foreach (var p in allowed)
                flow.AddPair(p.Blocker, p.Attacker, p.Weight * priorities + (preferredSet.Contains(p) ? 1 : 0));
            var quotaReward = allowed.Sum(p => p.Weight * priorities + 1) + 1;
            foreach (var a in quotas) flow.AddQuota(a, _minimums[a], quotaReward);
            var picked = flow.FindPairs();
            return picked is null ? null : allowed.Where((_, i) => picked[i]).ToList();
        }

        Choice Rate(List<Pair> result) => new(result, result.Sum(p => p.Weight), result.Count(preferredSet.Contains));
    }

    private static bool Better(Choice left, Choice right) =>
        left.Count > right.Count || (left.Count == right.Count && left.Kept > right.Kept);
}
