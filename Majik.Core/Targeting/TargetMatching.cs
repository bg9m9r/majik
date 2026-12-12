namespace Majik.Core.Targeting;

/// <summary>Matches each target position to one distinct resource. After removing
/// the current position, a resource is available if it is free or its owner can
/// move along an alternating path to a free resource. One reverse search finds
/// every such path for the prompt, regardless of how many answers it offers.</summary>
internal sealed class TargetMatching
{
    private readonly List<int>[] _positionsFor;
    private readonly int[] _assigned;
    private readonly int[] _owner;
    private readonly int[] _next;
    private readonly Queue<int> _free = new();

    private TargetMatching(int[][] choices, int resources)
    {
        _positionsFor = Enumerable.Range(0, resources).Select(_ => new List<int>()).ToArray();
        for (int position = 0; position < choices.Length; position++)
            foreach (int target in choices[position])
                _positionsFor[target].Add(position);
        _owner = Enumerable.Repeat(-1, resources).ToArray();
        _assigned = Enumerable.Repeat(-1, choices.Length).ToArray();
        _next = new int[resources];
    }

    internal static TargetMatching? Create(int[][] choices, int resources, int[]? held)
    {
        var match = new TargetMatching(choices, resources);
        // CR 707.10c: keeping the whole copy is already a complete matching.
        if (held is not null)
        {
            for (int i = 0; i < held.Length; i++)
                match.Assign(i, held[i]);
            return match;
        }

        // A mandatory redirect needs a matching with no keep edges.
        for (int i = choices.Length - 1; i >= 0; i--)
        {
            match.FindOffers(i);
            int target = Array.FindIndex(choices[i], match.Available);
            if (target < 0) return null;
            match.Take(i, choices[i][target]);
        }
        return match;
    }

    // O(positions + resources + edges). Earlier answers are fixed and may
    // never be displaced. Each reachable resource enters the queue once.
    internal void FindOffers(int position)
    {
        if (_assigned[position] >= 0) _owner[_assigned[position]] = -1;
        _assigned[position] = -1;
        Array.Fill(_next, -1);
        for (int target = 0; target < _owner.Length; target++)
        {
            if (_owner[target] >= 0) continue;
            _next[target] = target;
            _free.Enqueue(target);
        }
        while (_free.TryDequeue(out int target))
        {
            foreach (int other in _positionsFor[target])
            {
                int occupied = _assigned[other];
                if (other <= position || occupied < 0 || Available(occupied)) continue;
                _next[occupied] = target;
                _free.Enqueue(occupied);
            }
        }
    }

    internal bool Available(int target) => _next[target] >= 0;

    internal void Take(int position, int target)
    {
        // Follow the recorded path, moving each displaced position exactly once.
        while (position >= 0)
        {
            int displaced = _owner[target];
            Assign(position, target);
            target = _next[target];
            position = displaced;
        }
    }

    private void Assign(int position, int target)
    {
        _assigned[position] = target;
        _owner[target] = position;
    }
}
