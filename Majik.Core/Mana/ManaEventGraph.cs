using System.Numerics;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Mana;

// Each alternative deposits mana and creates a group of mandatory children.
// A group has a finite resolution only if every child has one (CR 731.4).
internal sealed class ManaEventGraph
{
    internal sealed record Edge(ManaCost Printed, ManaCost Final, ReplacementOrder<ManaAddition>? Order,
        ManaAddedEvent? Next);
    internal sealed record Firing(ManaFiring Trigger, IReadOnlyList<Edge> Edges);
    private readonly Dictionary<ManaAddedEvent, IReadOnlyList<Firing>> nodes = [];
    private readonly Dictionary<ManaAddedEvent, BigInteger> distances = [];
    internal IReadOnlyList<Firing> Roots { get; }

    internal ManaEventGraph(IReadOnlyList<ManaFiring> roots)
    {
        var work = new Queue<ManaAddedEvent>();
        IReadOnlyList<Firing> Expand(IReadOnlyList<ManaFiring> group)
        {
            var result = group.Select(f => new Firing(f, f.Options.SelectMany(raw =>
                Outcomes(f.Recipient, f.Card, raw, f.Controller).Select(outcome => outcome with
                {
                    Next = outcome.Final.IsZero ? null : TriggeredMana.Added(f.Recipient, f.Card, outcome.Final)
                })).ToList())).ToList();
            foreach (var edge in result.SelectMany(f => f.Edges))
                if (edge.Next is { } next && nodes.TryAdd(next, [])) work.Enqueue(next);
            return result;
        }
        var manager = roots.FirstOrDefault()?.Recipient.Game?.Services.Triggers;
        Roots = Expand(roots);
        while (work.TryDequeue(out var addition)) nodes[addition] = Expand(manager?.ManaFirings(addition) ?? []);

        bool changed;
        do
        {
            changed = false;
            foreach (var (node, group) in nodes)
            {
                BigInteger? distance = 0;
                foreach (var firing in group)
                {
                    var child = firing.Edges.Min(Distance);
                    if (child == null) { distance = null; break; }
                    distance += child + 1;
                }
                if (distance == null || distances.TryGetValue(node, out var known) && distance >= known) continue;
                distances[node] = distance.Value;
                changed = true;
            }
        } while (changed);
    }

    // A choice can lead to a different closed cycle. Only prove this repeated
    // event when every alternative leads back to it; a path that can stay in
    // another component continues to ask its player.
    internal bool AllChoicesReturnTo(ManaAddedEvent repeated)
    {
        var returns = new HashSet<ManaAddedEvent> { repeated };
        bool Returns(IReadOnlyList<Firing> group) => group.Count != 0 &&
            group.All(f => f.Edges.Count != 0 && f.Edges.All(e => e.Next != null && returns.Contains(e.Next)));
        bool changed;
        do
        {
            changed = false;
            foreach (var (node, group) in nodes)
                if (!returns.Contains(node) && Returns(group)) changed |= returns.Add(node);
        } while (changed);
        return Returns(Roots);
    }

    internal BigInteger? Distance(Edge edge) => edge.Next is not { } next ? BigInteger.Zero
        : distances.TryGetValue(next, out var distance) ? distance : null;

    internal static IReadOnlyList<Edge> Outcomes(Player player, object? source, ManaCost raw, Player? controller = null)
    {
        var bus = player.Game?.Services.Replacements;
        if (raw.IsZero || bus is null || !bus.Has<ManaAddition>()) return [new(raw, raw, null, null)];
        var intent = new ManaAddition(player, controller ?? player, source, raw);
        return intent.Orders(bus).DistinctBy(o => o.Result?.Mana ?? ManaCost.Zero)
            .Select(o => new Edge(raw, o.Result?.Mana ?? ManaCost.Zero, o, null)).ToList();
    }

    internal static ManaCost Commit(Player player, object? source, Edge edge, Player? controller = null) =>
        edge.Order is null ? edge.Final : player.Game!.Services.Replacements.ApplyInOrder(
            new ManaAddition(player, controller ?? player, source, edge.Printed), edge.Order.Effects)?.Mana ?? ManaCost.Zero;

    internal static int ChooseOrder(Player player, IReadOnlyList<Edge> orders, Queue<ManaSelection>? plan,
        ObjectRef source, bool shortest, Func<Edge, BigInteger?>? distance = null)
    {
        if (orders.Count == 1) return 0;
        if (plan != null && plan.TryPeek(out var pick) && pick.Source == source && pick.Chooser == player
            && pick.ReplacementOrder is int order && order >= 0 && order < orders.Count && orders[order].Final == pick.Output)
        {
            plan.Dequeue();
            return order;
        }
        if (shortest && distance != null) return Enumerable.Range(0, orders.Count).Where(i => distance(orders[i]) != null)
            .DefaultIfEmpty(0).MinBy(i => distance(orders[i]));
        return player.Game?.Services.Replacements.OrderChooser?.Invoke(player,
            orders.Select(e => string.Join(", then ", e.Order!.Effects.Select(r => r.ToString()))
                + " → " + e.Final.ToBraceString()).ToList()) ?? 0;
    }

    // Least fixed point of all terminating derivations. The cap applies only to
    // the search key. A witness retains the actual units and the order of play.
    internal IReadOnlyList<ManaBundle> Payments(Player payer, int demand)
    {
        var symbols = new Dictionary<ManaUnit, int>();
        string Key(ManaBundle bundle) => string.Join(",", bundle.Units.GroupBy(u =>
        {
            if (!symbols.TryGetValue(u, out var id)) symbols[u] = id = symbols.Count;
            return id;
        }).OrderBy(g => g.Key).Select(g => $"{g.Key}:{Math.Min(demand, g.Count())}"));

        var results = nodes.Keys.ToDictionary(n => n, _ => new Dictionary<string, ManaBundle>());
        var empty = new ManaBundle([], []);
        IEnumerable<ManaBundle> Derive(IReadOnlyList<Firing> group)
        {
            IReadOnlyList<ManaBundle> prefix = [empty];
            foreach (var (trigger, edges) in group)
            {
                var next = new Dictionary<string, ManaBundle>();
                foreach (var printed in edges.GroupBy(e => e.Printed))
                {
                    var orders = printed.ToArray();
                    for (var i = 0; i < orders.Length; ++i)
                    {
                        var edge = orders[i];
                        IEnumerable<ManaBundle> tails = edge.Next == null ? [empty] : results[edge.Next].Values;
                        var choices = new List<ManaSelection>();
                        if (trigger.Options.Count > 1) choices.Add(new(trigger.Source, trigger.Chooser, edge.Printed));
                        if (orders.Length > 1) choices.Add(new(trigger.Source, trigger.Recipient, edge.Final, i));
                        var units = trigger.Recipient == payer ? trigger.Units(edge.Final) : [];
                        foreach (var before in prefix)
                        foreach (var after in tails)
                        {
                            var witness = new ManaBundle([..before.Units, ..units, ..after.Units],
                                [..before.Choices, ..choices, ..after.Choices]);
                            next.TryAdd(Key(witness), witness);
                        }
                    }
                }
                prefix = next.Values.ToArray();
            }
            return prefix;
        }

        bool changed;
        do
        {
            changed = false;
            foreach (var (node, group) in nodes)
            {
                if (!distances.ContainsKey(node)) continue;
                foreach (var bundle in Derive(group))
                    changed |= results[node].TryAdd(Key(bundle), bundle);
            }
        } while (changed);
        return Derive(Roots).OrderBy(b => b.Choices.Count).ToArray();
    }
}
