namespace Majik.Core.Combat;

/// <summary>Weighted bipartite matching for one fixed set of minimum-blocker attackers.</summary>
internal sealed class BlockMatching
{
    private sealed class Arc(int to, int remaining, long cost)
    {
        public int To { get; } = to;
        public long Cost { get; } = cost;
        public int Remaining { get; set; } = remaining;
        public Arc Reverse { get; set; } = null!;
    }

    private readonly List<Arc>[] _graph;
    private readonly List<Arc> _pairs = new();
    private readonly List<Arc> _quotas = new();
    private readonly int _attackerStart;
    private readonly int _sink;
    private readonly CombatDeclarationRules.BlockSearchWork? _work;

    public BlockMatching(int[] capacities, int attackers, CombatDeclarationRules.BlockSearchWork? work)
    {
        _attackerStart = 1 + capacities.Length;
        _sink = _attackerStart + attackers;
        _graph = Enumerable.Range(0, _sink + 1).Select(_ => new List<Arc>()).ToArray();
        _work = work;
        for (var b = 0; b < capacities.Length; b++) Connect(0, 1 + b, capacities[b], 0);
        for (var a = _attackerStart; a < _sink; a++) Connect(a, _sink, capacities.Length, 0);
    }

    public void AddPair(int blocker, int attacker, long reward) =>
        _pairs.Add(Connect(1 + blocker, _attackerStart + attacker, 1, -reward));

    // Satisfying the lower quota takes priority over all pair rewards combined.
    public void AddQuota(int attacker, int minimum, long reward) =>
        _quotas.Add(Connect(_attackerStart + attacker, _sink, minimum, -reward));

    public bool[]? FindPairs()
    {
        // Initially only forward arcs have capacity. Their topological order gives
        // feasible potentials for Dijkstra once reverse arcs become available.
        var potential = new long[_graph.Length];
        for (var i = 0; i < _sink; i++)
            foreach (var arc in _graph[i])
                if (arc.Remaining > 0)
                    potential[arc.To] = Math.Min(potential[arc.To], potential[i] + arc.Cost);

        var distance = new long[_graph.Length];
        var via = new Arc?[_graph.Length];
        var queue = new PriorityQueue<int, (long Distance, long Order)>();
        while (true)
        {
            Array.Fill(distance, long.MaxValue);
            Array.Clear(via);
            queue.Clear();
            distance[0] = 0;
            long order = 0;
            queue.Enqueue(0, (0, order++));
            while (queue.TryDequeue(out var at, out var priority))
            {
                if (priority.Distance != distance[at]) continue;
                foreach (var arc in _graph[at])
                {
                    if (arc.Remaining == 0) continue;
                    if (_work is not null) _work.Steps++;
                    var next = distance[at] + arc.Cost + potential[at] - potential[arc.To];
                    if (next >= distance[arc.To]) continue;
                    distance[arc.To] = next;
                    via[arc.To] = arc;
                    queue.Enqueue(arc.To, (next, order++));
                }
            }

            if (via[_sink] is null || distance[_sink] + potential[_sink] - potential[0] >= 0) break;
            for (var i = 0; i < potential.Length; i++)
                if (distance[i] != long.MaxValue) potential[i] += distance[i];
            for (var at = _sink; at != 0;)
            {
                var arc = via[at]!;
                arc.Remaining--;
                arc.Reverse.Remaining++;
                at = arc.Reverse.To;
            }
        }
        return _quotas.Any(q => q.Remaining > 0) ? null : _pairs.Select(p => p.Remaining == 0).ToArray();
    }

    private Arc Connect(int from, int to, int capacity, long cost)
    {
        var arc = new Arc(to, capacity, cost);
        var reverse = new Arc(from, 0, -cost) { Reverse = arc };
        arc.Reverse = reverse;
        _graph[from].Add(arc);
        _graph[to].Add(reverse);
        return arc;
    }
}
