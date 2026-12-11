using System.Text;

namespace Majik.Core.Api.Tests.Catalog;

internal static class CatalogNodePlan
{
    private static readonly int[] Milestones = [0, 25, 50, 100, 200, 300, 500, 1_000];

    internal sealed record Step(string Id, string[] Nodes, int PoolUses, int PoolNeed, int TargetNeed);
    internal sealed record Need(string[] Nodes, bool Target, bool Held);
    internal sealed record Count(int Budget, int Pool, int Target, int Decks);

    internal static Step[] Order(IEnumerable<Step> steps) => [.. steps
        .OrderByDescending(s => s.PoolUses > 1)
        .ThenByDescending(s => s.PoolUses)
        .ThenByDescending(s => s.TargetNeed)
        .ThenBy(s => s.Id, StringComparer.Ordinal)];

    internal static Count[] Coverage(Need[] cards, int[][] decks, Step[] order)
    {
        var byNode = cards.SelectMany((need, i) => need.Nodes.Select(node => (node, i))).ToLookup(x => x.node, x => x.i);
        var byCard = decks.SelectMany((members, i) => members.Select(card => (card, i))).ToLookup(x => x.card, x => x.i);
        var left = cards.Select(c => c.Nodes.Length + (c.Held ? 1 : 0)).ToArray();
        var deckLeft = decks.Select(d => d.Count(i => left[i] != 0)).ToArray();
        var pool = left.Count(n => n == 0);
        var target = cards.Where((c, i) => c.Target && left[i] == 0).Count();
        var coveredDecks = deckLeft.Count(n => n == 0);
        var budget = 0;
        var curve = new List<Count> { new(0, pool, target, coveredDecks) };

        foreach (var group in order)
        {
            foreach (var node in group.Nodes)
            foreach (var card in byNode[node])
            {
                if (--left[card] != 0) continue;
                pool++;
                if (cards[card].Target) target++;
                foreach (var deck in byCard[card])
                    if (--deckLeft[deck] == 0) coveredDecks++;
            }
            budget += group.Nodes.Length;
            curve.Add(new Count(budget, pool, target, coveredDecks));
        }
        return [.. curve];
    }

    internal static void Write(AbilityCatalog.Result catalog, CatalogDemand.Card[] pool, IReadOnlySet<string> targets,
        CatalogDemand.Card[][] decks, int limit, StringBuilder text, Action<object[]> row, Action<int> divider,
        Action<int, int> truncation)
    {
        var cards = pool.Concat(decks.SelectMany(d => d)).DistinctBy(c => c.Name).ToArray();
        var cardIds = cards.Select((card, i) => (card.Name, i)).ToDictionary(c => c.Name, c => c.i);
        var deckIds = decks.Select(d => d.Select(c => cardIds[c.Name]).ToArray()).ToArray();
        var nodes = catalog.Nodes.ToDictionary(n => n.Id);
        var needs = cards.Select(c => new Need(
            c.Work is null ? [] : [.. c.Work.Lines.SelectMany(l => l.SchedulableNodes).Select(n => n.Id).Distinct()],
            targets.Contains(c.Name),
            c.Work is { } w && (w.Gates.Length > 0 || w.Lines.Any(l => l.Opaque)))).ToArray();
        var pending = needs.SelectMany((need, i) => need.Nodes.Select(n => (Node: nodes[n], Card: i)))
            .ToLookup(x => x.Node, x => x.Card);

        // Candidate labels do not identify a shared engine mechanism. Only a named catalog family can group readings.
        var order = Order(pending.GroupBy(g => g.Key.Family == AbilityCatalog.Unique
                || g.Key.Family.StartsWith("candidate:", StringComparison.Ordinal) ? g.Key.Id : g.Key.Family)
            .Select(group =>
            {
                var members = group.Select(g => g.Key).ToArray();
                var affected = group.SelectMany(g => g).Distinct().ToArray();
                var uses = members.Length == 1 ? members[0].Cards : members
                    .SelectMany(n => catalog.Index.Nodes[(n.Kind, n.Reading)]).Select(o => o.Card).Distinct().Count();
                return new Step(group.Key, [.. members.Select(n => n.Id).Order(StringComparer.Ordinal)],
                    uses, affected.Length, affected.Count(i => needs[i].Target));
            }));
        var curve = Coverage(needs, deckIds, order);

        text.AppendLine().AppendLine("## Node planning across the pool").AppendLine();
        text.AppendLine($"The pool contains {pool.Length} cards. The target contains {targets.Count} distinct cards"
            + (decks.Length == 0 ? " from the Commander top 1,000." : $" from {decks.Length} decks."));
        text.AppendLine("Shared readings are ordered by distinct cards using them across the entire pool. "
            + "Target cards still needing the reading break ties. One-card readings come last, with target work first. "
            + $"Named catalog families group readings into a single step ({order.Count(s => s.Nodes.Length > 1)} grouped steps).");
        text.AppendLine("Projected coverage counts cards and decks whose catalog sets are covered, including cards already playable. "
            + "Opaque lines and known engine holds stay open. Actual playability still requires definitions, whole-line round trips, "
            + "typed family membership, composition and scenario proofs, per-card checks including line 0, and the live playability gate. "
            + "The splitter provides a rough inventory. A record on a card that prints a node supplies no proof of reuse.").AppendLine();

        text.AppendLine("### Cumulative catalog coverage").AppendLine();
        row(["Node budget", "Pool cards covered", "Target cards covered", "Target decks covered"]);
        divider(4);
        void WriteCount(object budget, Count count) => row([budget, count.Pool, count.Target, count.Decks]);
        foreach (var budget in Milestones) WriteCount(budget, curve.Last(c => c.Budget <= budget));
        var shared = curve[order.Count(s => s.PoolUses > 1)];
        WriteCount($"End of shared nodes ({shared.Budget})", shared);
        WriteCount($"End ({curve[^1].Budget})", curve[^1]);

        text.AppendLine().AppendLine("### Recommended steps by pool frequency").AppendLine();
        row(["Step", "Node or named family", "Pool cards using it", "Unplayable pool cards needing it", "Target cards needing it",
            "Nodes spent", "Cumulative catalog coverage (pool / target / decks)"]);
        divider(7);
        var shown = Math.Min(order.Length, limit);
        for (var i = 0; i < shown; i++)
        {
            var step = order[i];
            var label = string.Join(" / ", step.Nodes.Select(id => $"{id} · {nodes[id].Kind}: {nodes[id].Reading}"));
            if (step.Nodes.Length > 1) label = step.Id + " · " + label;
            var point = curve[i + 1];
            row([i + 1, label, step.PoolUses, step.PoolNeed, step.TargetNeed, point.Budget,
                $"{point.Pool} / {point.Target} / {point.Decks}"]);
        }
        truncation(order.Length, shown);
    }
}
