using System.Text;
using Majik.Core.CardData;
using Majik.Core.CardText;

namespace Majik.Core.Api.Tests.Catalog;

/// <summary>Plans over the existing occurrence index without assigning proof to a crude split.</summary>
internal static class CatalogNodePlan
{
    private static readonly int[] Milestones = [25, 50, 100, 200, 300, 500, 1_000];

    internal sealed record Deck(string Name, string[] Cards);
    internal sealed record Priority(string Id, int PoolNeed, int TargetNeed, int PoolUses, bool Shared);
    private sealed record CardPlan(string Name, int Weight, bool Playable, string[] Nodes, string[] Rows,
        string[] EngineIssues, string[] PilotIssues, bool Opaque, bool PilotUnread, bool OtherHold);

    private sealed class Fact(AbilityCatalog.NodeRow node, IReadOnlyList<AbilityCatalog.Occurrence> occurrences)
    {
        internal AbilityCatalog.NodeRow Node { get; } = node;
        internal IReadOnlyList<AbilityCatalog.Occurrence> Occurrences { get; } = occurrences;
        internal HashSet<string> ToBuild { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> TargetToBuild { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Issues { get; } = new(StringComparer.Ordinal);
        internal bool Pending { get; set; }
        internal bool Target { get; set; }
        internal bool TargetPending { get; set; }
        internal bool PilotRead { get; set; }
        internal bool TargetPilotRead { get; set; }
    }

    internal static IOrderedEnumerable<Priority> MostCommon(IEnumerable<Priority> units) => units
        .OrderByDescending(u => u.Shared)
        .ThenByDescending(u => !u.Shared && u.TargetNeed > 0)
        .ThenByDescending(u => u.PoolNeed)
        .ThenByDescending(u => u.TargetNeed)
        .ThenByDescending(u => u.PoolUses)
        .ThenBy(u => u.Id, StringComparer.Ordinal);

    internal static void Write(AbilityCatalog.Result catalog, IReadOnlyDictionary<string, string[]> dependencies,
        IReadOnlyDictionary<string, int> targets, Deck[] decks, CatalogPilotSnapshot? pilot,
        StringBuilder text, Action<object[]> row, Action<int> divider)
    {
        var facts = catalog.Nodes.ToDictionary(n => n.Id, n => new Fact(n, catalog.Index.Nodes[(n.Kind, n.Reading)]), StringComparer.Ordinal);
        var nodesByCard = facts.Values.SelectMany(n => n.Occurrences.Select(o => (Fact: n, Occurrence: o)))
            .ToLookup(x => x.Occurrence.Card, StringComparer.Ordinal);
        var rows = catalog.Rows.ToDictionary(r => r.Text, StringComparer.Ordinal);
        var pool = AbilityCatalog.Pool().ToDictionary(c => c.Name, StringComparer.Ordinal);
        var opaqueRows = new HashSet<string>(StringComparer.Ordinal);
        var targetOpaqueRows = new HashSet<string>(StringComparer.Ordinal);
        var opaqueOccurrences = 0;
        var targetOpaqueOccurrences = 0;
        var fallbackOccurrences = 0;
        var targetFallbackOccurrences = 0;
        var unreadOccurrences = 0;
        var targetUnreadOccurrences = 0;

        CardPlan Build(string name)
        {
            var weight = targets.GetValueOrDefault(name);
            var (status, reason, proof) = CatalogDemand.Inspect(name, pool.GetValueOrDefault(name));
            if (status == CatalogDemand.Coverage.Playable) return new(name, weight, true, [], [], [], [], false, false, false);

            var engineIssues = new HashSet<string>(CatalogDemand.IssueIds(reason), StringComparer.Ordinal);
            var pilotIssues = new HashSet<string>(StringComparer.Ordinal);
            var nodeNeeds = new HashSet<string>(StringComparer.Ordinal);
            var rowNeeds = new HashSet<string>(StringComparer.Ordinal);
            var nodesByLine = nodesByCard[name].ToLookup(n => n.Occurrence.Line);
            var opaque = false;
            var pilotUnread = false;

            foreach (var line in catalog.Index.Lines.GetValueOrDefault(name, []).GroupBy(l => l.Line))
            {
                var entries = nodesByLine[line.Key].ToArray();
                foreach (var (fact, _) in entries)
                    if (weight > 0) fact.Target = true;
                if (proof is null || (proof.Lines.Count != 0 && !proof.Lines.Contains(line.Key))) continue;

                var members = line.Select(l => rows[l.Row]).ToArray();
                var lineIssues = members.SelectMany(r => dependencies.GetValueOrDefault(r.Id, [])).ToHashSet(StringComparer.Ordinal);
                engineIssues.UnionWith(lineIssues);
                rowNeeds.UnionWith(members.Select(r => r.Id));

                var isFallback = entries.Length == 0 || entries.Any(n => n.Fact.Node.Kind == NodeSplitter.Line);
                var isOpaque = isFallback || (entries.Length == 1 && entries[0].Fact.Node.Kind == NodeSplitter.Effect);
                var pilotReading = entries.Length == 0 ? null : pilot?.Find(entries[0].Occurrence);
                if (pilotReading is { RoundTripped: false })
                {
                    pilotUnread = true;
                    unreadOccurrences++;
                    if (weight > 0) targetUnreadOccurrences++;
                    pilotIssues.UnionWith(pilotReading.Issues);
                    lineIssues.UnionWith(pilotReading.Issues);
                }
                if (isOpaque)
                {
                    opaque = true;
                    opaqueOccurrences++;
                    opaqueRows.UnionWith(members.Select(r => r.Id));
                    if (isFallback) fallbackOccurrences++;
                    if (weight > 0)
                    {
                        targetOpaqueOccurrences++;
                        targetOpaqueRows.UnionWith(members.Select(r => r.Id));
                        if (isFallback) targetFallbackOccurrences++;
                    }
                }

                foreach (var (fact, _) in entries)
                {
                    fact.Pending = true;
                    if (pilotReading is { RoundTripped: true }) fact.PilotRead = true;
                    if (weight > 0)
                    {
                        fact.TargetPending = true;
                        if (pilotReading is { RoundTripped: true }) fact.TargetPilotRead = true;
                    }

                    // An opaque clause has no verified component reading. Keep the line as a hold.
                    if (isOpaque && (entries.Length == 1 || fact.Node.Kind == NodeSplitter.Line)) continue;

                    fact.ToBuild.Add(name);
                    if (weight > 0) fact.TargetToBuild.Add(name);
                    fact.Issues.UnionWith(lineIssues);
                    nodeNeeds.Add(fact.Node.Id);
                }
            }

            var other = rowNeeds.Count == 0 && engineIssues.Count == 0
                || status == CatalogDemand.Coverage.BuiltInPart && engineIssues.Count == 0 && reason != proof?.Reason
                    && !UnsupportedSpells.Contains(name);
            return new(name, weight, false, [.. nodeNeeds], [.. rowNeeds], [.. engineIssues], [.. pilotIssues], opaque, pilotUnread, other);
        }

        var cards = pool.Keys.Concat(targets.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(Build).ToArray();
        var cardIds = cards.Select((c, i) => (c.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.Ordinal);
        var deckIds = decks.Select(d => d.Cards.Select(c => cardIds[c]).ToArray()).ToArray();
        var nodeNeedsForCards = cards.Select(c => new CatalogSetCoverage.Need(c.Nodes, c.Weight,
            c.Opaque || c.OtherHold || c.EngineIssues.Length > 0 || c.PilotUnread)).ToArray();
        var lineNeedsForCards = cards.Select(c => new CatalogSetCoverage.Need(c.Rows, c.Weight, c.OtherHold || c.EngineIssues.Length > 0)).ToArray();

        // Candidate and unique labels are placeholders. Only a named reader/family groups readings.
        var groups = facts.Values.Where(f => f.ToBuild.Count > 0).GroupBy(f =>
            f.Node.Family == AbilityCatalog.Unique || f.Node.Family.StartsWith("candidate:", StringComparison.Ordinal)
                ? f.Node.Id : f.Node.Family, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        var common = MostCommon(groups.Select(g => new Priority(g.Key,
            g.Value.SelectMany(f => f.ToBuild).Distinct(StringComparer.Ordinal).Count(),
            g.Value.SelectMany(f => f.TargetToBuild).Distinct(StringComparer.Ordinal).Count(),
            g.Value.SelectMany(f => f.Occurrences.Select(o => o.Card)).Distinct(StringComparer.Ordinal).Count(),
            g.Value.Any(f => f.Node.Cards > 1)))).ToArray();
        var order = common.SelectMany(g => groups[g.Id].Select(f => f.Node.Id).Order(StringComparer.Ordinal)).ToArray();
        var groupEnds = new int[common.Length];
        var used = 0;
        for (var i = 0; i < common.Length; i++) groupEnds[i] = used += groups[common[i].Id].Length;

        var commonResult = CatalogSetCoverage.Apply(nodeNeedsForCards, deckIds, order);
        var greedyNodes = CatalogSetCoverage.Greedy(nodeNeedsForCards, deckIds);
        var greedyLines = CatalogSetCoverage.Greedy(lineNeedsForCards, deckIds);
        var (deckFirst, focused) = CatalogSetCoverage.DeckFirst(nodeNeedsForCards, deckIds);

        text.AppendLine().AppendLine("## Node planning across the pool").AppendLine();
        text.AppendLine($"The pool contains {pool.Count} cards. The target contains {targets.Count} distinct cards"
            + (decks.Length == 0 ? " by popularity." : $" from {decks.Length} decks."));
        text.AppendLine("Recommended order uses distinct unplayable pool cards needing a reading, with target cards breaking ties. "
            + "Single-card readings follow shared work, with target-card one-offs first. Named catalog families group readings; candidate IDs alone provide no mechanism or reader grouping.");
        text.AppendLine($"{groups.Count(g => g.Value.Length > 1)} steps group multiple readings using a named catalog family.");
        text.AppendLine("The curves show exact exhaustion of catalog reading sets. Actual playability still requires whole-line round trips, typed family membership, "
            + "composition and scenario proofs, definitions, card checks (including line 0), and the live playability gate. "
            + "The crude splitter supplies inventory; the frozen pilot supplies round-trip evidence for only its measured occurrences. Neither establishes that each reading is reusable in every context.");
        text.AppendLine("A node marked implemented in nodes.tsv is on a card with a record. That says nothing about whether the part or its shared family is proved.");
        text.AppendLine(pilot is null
            ? "L11 snapshot unavailable. Supply --pilot with the local PR #5460 revision to show the frozen reader overlap."
            : $"L11 source is {pilot.Revision} from PR #5460. Exact card, line and printed text join part1-lines.tsv to unread.tsv by frozen grouping key. "
                + "The read column records overlap with whole-line round trips. No L11 reading is credited as delivered: the pilot gate remains open, "
                + "and the frozen results do not identify shared catalog-node proof or cover other occurrences of the same node.").AppendLine();

        row(["Scope", "Pool frequency", "Distinct catalog readings", "Every containing line already proved", "Still open", "Open with L11 read overlap", "Credited as L11 delivered"]);
        divider(7);
        foreach (var target in new[] { false, true })
        foreach (var shared in new[] { true, false })
        {
            // Pool totals include all readings on unplayable cards, including locally proved occurrences.
            var inScope = facts.Values.Where(f => (f.Node.Cards >= 2) == shared && (target ? f.Target
                : f.Occurrences.Any(o => !cards[cardIds[o.Card]].Playable))).ToArray();
            var open = inScope.Count(f => target ? f.TargetPending : f.Pending);
            var overlap = inScope.Count(f => target ? f.TargetPilotRead : f.PilotRead);
            row([target ? "Target" : "Pool", shared ? "Shared (2+)" : "One-off", inScope.Length, inScope.Length - open,
                open, pilot is null ? "—" : overlap, 0]);
        }

        text.AppendLine().AppendLine("### Work the node order leaves open").AppendLine();
        row(["Hold", "Pool", "Target"]);
        divider(3);
        row(["Cards requiring a one-off node", cards.Count(c => c.Nodes.Any(n => facts[n].Node.Cards == 1)),
            cards.Count(c => c.Weight > 0 && c.Nodes.Any(n => facts[n].Node.Cards == 1))]);
        row(["Opaque open paragraph occurrences", opaqueOccurrences, targetOpaqueOccurrences]);
        row(["Distinct catalog wordings in opaque paragraphs", opaqueRows.Count, targetOpaqueRows.Count]);
        row(["Explicit splitter fallbacks within those occurrences", fallbackOccurrences, targetFallbackOccurrences]);
        row(["Open occurrences rejected in the L11 frozen reader", unreadOccurrences, targetUnreadOccurrences]);
        row(["Cards with opaque paragraphs", cards.Count(c => c.Opaque), cards.Count(c => c.Weight > 0 && c.Opaque)]);
        row(["Cards with other card-level holds", cards.Count(c => c.OtherHold), cards.Count(c => c.Weight > 0 && c.OtherHold)]);
        foreach (var group in cards.SelectMany(c => c.EngineIssues.Concat(c.PilotIssues).Distinct(StringComparer.Ordinal)
                     .Select(issue => (issue, c.Weight))).GroupBy(x => x.issue).OrderBy(g => g.Key, StringComparer.Ordinal))
            row([group.Key, group.Count(), group.Count(c => c.Weight > 0)]);
        text.AppendLine().AppendLine("The node route holds paragraphs with an explicit fallback or a single opaque effect. The whole-wording route can schedule them. "
            + "Issue counts cover the engine's reported refusal, catalog row dependencies and exact L11 reader refusals with an assigned item. "
            + "An item on an affected paragraph may hold another component of that paragraph. "
            + "The source records only the first engine refusal and lacks a complete mechanism map.").AppendLine();

        text.AppendLine("### Cumulative catalog coverage").AppendLine();
        text.AppendLine("Greedy picks the unit with the greatest summed gain in card closeness, weighted by the number of target decks using each card "
            + "(weight 1 in the popular cohort and 0 outside the target). A card with r requirements still open contributes weight / (r × (r + 1)) "
            + "to each remaining unit, with a known hold occupying one requirement.").AppendLine();

        row(["Budget", "Most-common nodes", "Greedy nodes", "Greedy whole wordings", "Deck-first nodes"]);
        divider(5);
        foreach (var budget in new[] { 0 }.Concat(Milestones))
        {
            var groupBudget = groupEnds.LastOrDefault(n => n <= budget);
            row([budget, Counts(commonResult.At(groupBudget)), Counts(greedyNodes.At(budget)), Counts(greedyLines.At(budget)),
                decks.Length == 0 ? "—" : Counts(deckFirst.At(budget))]);
        }
        var sharedCount = common.Count(g => g.Shared);
        var sharedBudget = sharedCount == 0 ? 0 : groupEnds[sharedCount - 1];
        row(["End of shared nodes", Counts(commonResult.At(sharedBudget)) + $" ({sharedBudget} units)", "—", "—", "—"]);
        row(["End", Ending(commonResult), Ending(greedyNodes), Ending(greedyLines), decks.Length == 0 ? "—" : Ending(deckFirst)]);
        text.AppendLine().AppendLine("Each cell is pool cards / target cards / decks satisfying the catalog sets, including those already playable. "
            + "The end row gives the units actually selected. The deck-first route only schedules nodes on the target decks.");

        var firstLead = groupEnds.FirstOrDefault(n => greedyNodes.At(n).Target > commonResult.At(n).Target);
        if (firstLead > 0)
        {
            var prefix = groupEnds.LastOrDefault(n => n < firstLead);
            var switchBudget = Math.Min(order.Length, prefix + 25);
            var switched = CatalogSetCoverage.Greedy(nodeNeedsForCards, deckIds, order.Take(prefix));
            var switchedCounts = switched.At(switchBudget);
            var commonCounts = commonResult.At(groupEnds.LastOrDefault(n => n <= switchBudget));
            text.AppendLine($"Greedy first leads on target coverage at node {firstLead}. "
                + $"Keeping {prefix} common-first nodes and then switching gives {Counts(switchedCounts)} at budget {switchBudget}, "
                + $"versus {Counts(commonCounts)} by continuing common-first.");
        }
        else text.AppendLine("Greedy never leads on target coverage at a common-first step boundary.");

        if (decks.Length > 0)
        {
            text.AppendLine().AppendLine("### Finish decks early").AppendLine();
            text.AppendLine("The deck-first comparison picks a deck without known holds when available, then minimizes the union of its remaining nodes. "
                + "For decks with holds, clearing their known nodes still leaves those cards open.").AppendLine();
            row(["Deck milestone", "Nodes when this many decks close", "Decks closed at milestone", "Nodes for this many least-work decks",
                "Held cards in those decks (with repeats)"]);
            divider(5);
            var completed = deckFirst.DeckCompletedAt.Select((at, deck) => (at, deck)).Where(d => d.at >= 0)
                .OrderBy(d => d.at).ThenBy(d => d.deck).ToArray();
            foreach (var count in new[] { 1, 5, 10 }.Where(n => n <= decks.Length))
            {
                var at = count <= completed.Length ? completed[count - 1].at : -1;
                row([count, at < 0 ? "Unreachable" : at,
                    string.Join(", ", completed.Where(d => d.at <= at).Select(d => decks[d.deck].Name)),
                    focused[count - 1].Units, focused.Take(count).Sum(s => s.HeldCards)]);
            }
        }

        text.AppendLine().AppendLine("### Recommended most-common-first steps").AppendLine();
        row(["Step", "Node or named family", "Target cards needing it", "Unplayable pool cards needing it", "Pool cards using it",
            "Mechanism items on affected occurrences", "Nodes spent", "Cumulative pool / target / decks"]);
        divider(8);
        for (var i = 0; i < common.Length; i++)
        {
            var group = common[i];
            var members = groups[group.Id];
            var label = string.Join(" / ", members.Select(f => f.Node.Id + " · " + f.Node.Kind + ": " + f.Node.Reading));
            if (members.Length > 1) label = group.Id + " · " + label;
            row([i + 1, label, group.TargetNeed, group.PoolNeed, group.PoolUses,
                string.Join(", ", members.SelectMany(f => f.Issues).Distinct().Order(StringComparer.Ordinal)),
                groupEnds[i], Counts(commonResult.At(groupEnds[i]))]);
        }

        text.AppendLine().AppendLine("### Distinct readings on unplayable target cards").AppendLine();
        row(["Node", "Reading", "Pool frequency", "Status in target", "Target cards with remaining node work", "L11 read overlap"]);
        divider(6);
        foreach (var fact in facts.Values.Where(f => f.Target).OrderBy(f => f.Node.Id, StringComparer.Ordinal))
            row([fact.Node.Id, fact.Node.Kind + ": " + fact.Node.Reading, fact.Node.Cards,
                !fact.TargetPending ? "Proof recorded" : fact.TargetToBuild.Count == 0 ? "Open inside opaque paragraph" : "Open node work",
                fact.TargetToBuild.Count, pilot is null ? "—" : fact.TargetPilotRead ? "Yes" : ""]);
    }

    private static string Counts((int Pool, int Target, int Decks) counts) => $"{counts.Pool} / {counts.Target} / {counts.Decks}";
    private static string Ending(CatalogSetCoverage.Result plan) => $"{Counts(plan.At(plan.Steps.Count))} ({plan.Steps.Count} units)";
}
