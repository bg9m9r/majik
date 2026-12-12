using Majik.Core.Stack;

namespace Majik.Core.Targeting;

internal sealed partial class TargetChange
{
    private bool MustDiffer(int slot, int other) =>
        slot == other || Request(slot)?.DistinctFromRequest == other || Request(other)?.DistinctFromRequest == slot;

    private bool CountsFit()
    {
        for (int slot = 0; slot < _original.Slots.Count; slot++)
        {
            int count = _original.Slots[slot].Count;
            if (Request(slot) is { } request && (count < request.MinTargets || count > request.MaxTargets))
                return false;
        }
        return true;
    }

    private sealed record Offers(TargetMatching Matching, int[] Keep, int[][] Candidates);

    private Offers? MatchOffers(object[][] pools, TargetChangeKind kind, out bool impossible)
    {
        impossible = false;
        // A distinct object (or mana value) is one resource per target word.
        // Explicitly distinct words share resources. Independent words may
        // freely reuse the same object (CR 115.3, 601.2c).
        if (kind == TargetChangeKind.One) return null;
        var slots = _positions.Select(p => p.Slot).ToHashSet();
        var linked = new Dictionary<int, int>();
        foreach (int slot in slots)
        {
            var request = Request(slot);
            if (request?.ControlledByRequest is not null) return null;
            if (request?.DistinctFromRequest is not int other || slot == other || !slots.Contains(other)) continue;
            // Each distinct-from request names an earlier word. Overlapping
            // pairs are not transitive: A and C may still share in A-B-C.
            if (!linked.TryAdd(slot, other) || !linked.TryAdd(other, slot)) return null;
        }
        var manaValues = slots.Where(s => TargetCandidateService.RequiresDifferentManaValues(Request(s)?.Description)).ToHashSet();
        if (manaValues.Any(linked.ContainsKey)) return null;

        // A bare ability can name multiple firings, whereas two StackEntry
        // targets distinguish those firings. This mixed relation isn't equality.
        var current = _positions.Select(p => p.Target.Current).ToArray();
        var targets = pools.SelectMany(pool => pool).Concat(current.OfType<object>()).ToArray();
        var entries = targets.OfType<StackEntry>().ToLookup(entry => entry.Object);
        var aliases = new Dictionary<object, StackEntry>();
        foreach (var bare in targets.OfType<IStackObject>().Where(t => t is not StackEntry).Distinct())
        {
            var names = entries[bare].Distinct().Take(2).ToArray();
            if (names.Length == 2) return null;
            if (names.Length == 1) aliases[bare] = names[0];
        }

        var resources = new Dictionary<(int Group, object Key), int>();
        int Resource(int slot, object target)
        {
            object key = target;
            if (manaValues.Contains(slot) && TargetCandidateService.TargetManaValue(target) is int mv) key = mv;
            else if (aliases.TryGetValue(target, out var entry)) key = entry;
            int group = linked.TryGetValue(slot, out int other) ? Math.Min(slot, other) : slot;
            var resource = (group, key);
            if (resources.TryGetValue(resource, out int id)) return id;
            id = resources.Count;
            resources.Add(resource, id);
            return id;
        }

        var keep = new int[_positions.Length];
        var options = new int[_positions.Length][];
        var edges = new int[_positions.Length][];
        for (int i = 0; i < _positions.Length; i++)
        {
            var (slot, held) = _positions[i];
            // A departed held object can be kept, but cannot consume the
            // resource of a permanent that returned to play (CR 400.7).
            keep[i] = Resource(slot, current[i] ?? held);
            var choices = new HashSet<int>();
            if (kind != TargetChangeKind.All) choices.Add(keep[i]);
            options[i] = new int[pools[slot].Length];
            for (int j = 0; j < options[i].Length; j++)
            {
                var candidate = pools[slot][j];
                int id;
                if (held.Names(candidate)) id = kind == TargetChangeKind.All ? -1 : keep[i];
                else id = Resource(slot, candidate);
                options[i][j] = id;
                if (id >= 0) choices.Add(id);
            }
            edges[i] = choices.ToArray();
        }

        // Two held targets can become alike after announcement (for example
        // by changing mana value). Both may be kept under CR 115.7d.
        if (kind != TargetChangeKind.All && keep.Distinct().Count() != keep.Length) return null;
        var matching = TargetMatching.Create(edges, resources.Count, kind == TargetChangeKind.All ? null : keep);
        impossible = matching is null;
        return matching is null ? null : new Offers(matching, keep, options);
    }

    // Relations such as "target creature that player controls" constrain a
    // whole proposal, beyond object uniqueness. Judge the decided prefix;
    // when one position remains, each of its choices can be checked directly.
    // An invalid final proposal retains the entire original set (CR 115.7).
    private bool AllowsProposal(object?[] proposal, TargetChangeKind kind, int prefix, IReadOnlyList<object>[] pools)
    {
        if (!Validate(proposal, kind, prefix, offered: true)) return false;
        if (prefix != proposal.Length - 1 || Validate(proposal, kind, proposal.Length, offered: true)) return true;
        foreach (var candidate in pools[_positions[prefix].Slot])
        {
            proposal[prefix] = candidate;
            bool valid = Validate(proposal, kind, proposal.Length, offered: true);
            proposal[prefix] = null;
            if (valid) return true;
        }
        return false;
    }
}
