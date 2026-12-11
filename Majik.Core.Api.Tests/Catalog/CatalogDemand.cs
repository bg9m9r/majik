using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Cards.Types;
using Majik.Core.Rules;

namespace Majik.Core.Api.Tests.Catalog;

/// <summary>Commander demand over the catalog's complete occurrence index. The TSV examples are truncated.</summary>
internal static class CatalogDemand
{
    internal const string InputVariable = "MAJIK_CATALOG_DEMAND";
    internal const string DecksVariable = "MAJIK_CATALOG_DECKS";
    internal const string OutputVariable = "MAJIK_CATALOG_DEMAND_OUT";
    private static readonly int[] Cuts = [100, 1_000, 2_000];
    private static readonly IReadOnlySet<string> NoUnits = new HashSet<string>(StringComparer.Ordinal);
    // These two catalog families are the whole-line comparison in the L11 pilot (#5382).
    private static readonly string[] PilotFamilies = ["family:combat-keyword", "family:tap-for-mana"];
    private static readonly Regex Issue = new(@"#\d+", RegexOptions.Compiled);

    internal sealed record Demand(int Rank, string Name, string? Type);
    internal sealed record Deck(string Name, string Code, string Date, string[] Commanders, string[] Cards);
    internal sealed record Unit(string Id, string Kind, string Text, int Rank, string PoolCompletes, string PoolShare, string Owner);

    internal enum Coverage { Playable, BuiltNotProved, NoDefinition, BuiltInPart }

    internal static Demand[] ReadDemand(TextReader input)
    {
        var rows = new List<Demand>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var number = 0;
        while (input.ReadLine() is { } line)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split('\t');
            if (rows.Count == 0 && fields[0].Equals("rank", StringComparison.OrdinalIgnoreCase)) continue;
            if (fields.Length is < 2 or > 3 || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var rank)
                || rank < 1 || string.IsNullOrWhiteSpace(fields[1]))
                throw new InvalidDataException($"Demand row {number} must contain a positive rank, a card name and optionally a type, tab-separated.");
            var name = fields[1].Trim();
            if (!names.Add(name)) throw new InvalidDataException($"Duplicate demand card on row {number}: {name}");
            rows.Add(new Demand(rank, name, fields.Length == 3 ? fields[2] : null));
        }
        if (rows.Count == 0) throw new InvalidDataException("The demand file has no cards.");
        return [.. rows.OrderBy(r => r.Rank).ThenBy(r => r.Name, StringComparer.Ordinal)];
    }

    internal static Deck[] ReadDecks(string path)
    {
        var decks = JsonSerializer.Deserialize<Deck[]>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (decks is null || decks.Length == 0 || decks.Any(d => d is null || string.IsNullOrWhiteSpace(d.Name)
            || string.IsNullOrWhiteSpace(d.Code) || string.IsNullOrWhiteSpace(d.Date) || d.Cards is null || d.Commanders is null
            || d.Cards.Length + d.Commanders.Length == 0 || d.Cards.Concat(d.Commanders).Any(string.IsNullOrWhiteSpace)))
            throw new InvalidDataException("Expected decks with a name, code, date, commanders and cards.");
        return decks;
    }

    // The owner baseline uses the engine's refusal reason for these three breakdowns.
    internal static (Coverage Status, string Reason, UnprovedCard? Proof) Inspect(string name, CardEntity? entity)
    {
        // The name predicate also serves tokens and hand-made cards, which may be absent from the pool.
        if (entity is null) return (Coverage.NoDefinition, "Card absent from the embedded pool.", null);
        if (CardImplementation.IsPlayable(name, out var reason)) return (Coverage.Playable, "", null);
        var proof = CardImplementation.NotProved(name);
        var status = proof?.Reason == reason ? Coverage.BuiltNotProved
            : reason!.Contains("with no card definition", StringComparison.Ordinal) ? Coverage.NoDefinition
            : Coverage.BuiltInPart;
        return (status, reason!, proof);
    }

    // Families/whole wordings and nodes are alternative ways of implementing a printed line.
    internal sealed record LineWork(int Number, string[] Rows, string[] Nodes)
    {
        internal bool CoveredBy(IReadOnlySet<string> landed) =>
            (Rows.Length > 0 && Rows.All(landed.Contains)) || (Nodes.Length > 0 && Nodes.All(landed.Contains));
    }

    internal sealed record CardWork(LineWork[] Lines, string[] Gates, bool CheckCharacteristics)
    {
        internal bool CoveredBy(IReadOnlySet<string> landed) =>
            Gates.Length == 0 && Lines.Length > 0 && Lines.All(l => l.CoveredBy(landed));

        internal bool NeedsOneOff(IReadOnlySet<string> shared) =>
            Gates.Any(g => !g.StartsWith('#')) || Lines.Any(l => !l.CoveredBy(shared));

        internal IEnumerable<(string Id, bool Completes, double Share)> Credit(
            IReadOnlySet<string> ranked, IReadOnlySet<string>? landed = null)
        {
            landed ??= NoUnits;
            var remaining = Lines.Where(l => !l.CoveredBy(landed)).Select(l =>
                new LineWork(l.Number, [.. l.Rows.Where(id => !landed.Contains(id))],
                    [.. l.Nodes.Where(id => !landed.Contains(id))])).ToArray();

            // Use one denominator per route, like next.tsv. Count each distinct blocker once per card.
            foreach (var route in new[] { remaining.SelectMany(l => l.Rows), remaining.SelectMany(l => l.Nodes) })
            {
                var blockers = route.Concat(Gates).Distinct(StringComparer.Ordinal).ToArray();
                foreach (var id in blockers.Where(ranked.Contains))
                    yield return (id, Gates.Length == 0 && remaining.All(l =>
                        (l.Rows.Length == 1 && l.Rows[0] == id) || (l.Nodes.Length == 1 && l.Nodes[0] == id)),
                        1.0 / blockers.Length);
            }
        }
    }

    private sealed record Card(string Name, Coverage Status, string Reason, CardWork? Work);
    private sealed record RankedCard(int Rank, bool Commander, Card Card);

    private sealed class Score(Unit unit)
    {
        public Unit Unit { get; } = unit;
        public int DeckCompletes { get; set; }
        public double DeckShare { get; set; }
        public double PopularCompletes { get; set; }
        public double PopularShare { get; set; }
        public int[] Completes { get; } = new int[Cuts.Length];
        public double[] Share { get; } = new double[Cuts.Length];

        public void Add(bool completes, double share, int deckCount, int? rank, int? position)
        {
            if (completes) DeckCompletes += deckCount;
            DeckShare += share * deckCount;
            if (position is null || position >= Cuts[^1]) return;

            var weight = 1.0 / Math.Log2(rank!.Value + 1.0);
            if (completes) PopularCompletes += weight;
            PopularShare += share * weight;
            for (var i = 0; i < Cuts.Length; i++)
            {
                if (position >= Cuts[i]) continue;
                if (completes) Completes[i]++;
                Share[i] += share;
            }
        }
    }

    internal static string Report(Demand[] demand, Deck[] decks, AbilityCatalog.Result catalog, string folder,
        int planTop = 1_000, CatalogPilotSnapshot? pilot = null)
    {
        var units = File.ReadLines(Path.Combine(folder, "next.tsv")).Skip(1)
            .Select(l => l.Split('\t')).Select(f => new Unit(f[1], f[2], f[8],
                int.Parse(f[0], CultureInfo.InvariantCulture), f[3], f[4], f[7])).ToArray();
        // The saved order must describe this catalog's units; stale input would silently omit new work.
        if (!units.Select(u => u.Id).ToHashSet(StringComparer.Ordinal).SetEquals(catalog.Next.Select(u => u.Id)))
            throw new InvalidDataException("next.tsv does not match this build. Refresh the ability catalog before reporting demand.");
        var dependencies = File.ReadLines(Path.Combine(folder, "rows.tsv")).Skip(1).Select(l => l.Split('\t'))
            .Where(f => f[12].Length > 0).ToDictionary(f => f[0], f => IssueIds(f[12]), StringComparer.Ordinal);
        var ranked = units.Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
        var rows = catalog.Rows.ToDictionary(r => r.Text, StringComparer.Ordinal);
        var rowUnits = catalog.Rows.ToDictionary(r => r.Id, RowUnit, StringComparer.Ordinal);
        var unitDependencies = dependencies.Where(d => ranked.Contains(rowUnits.GetValueOrDefault(d.Key) ?? ""))
            .ToLookup(d => rowUnits[d.Key], d => d.Value, StringComparer.Ordinal);
        var nodesByLine = catalog.Nodes.SelectMany(n => catalog.Index.Nodes[(n.Kind, n.Reading)]
            .Select(o => (o.Card, o.Line, Id: n.Cards > 1 ? "node:" + n.Id : "one-off:" + n.Id)))
            .ToLookup(n => (n.Card, n.Line), n => n.Id);
        var cards = new Dictionary<string, Card>(StringComparer.Ordinal);
        var pool = EmbeddedCardRepository.Shared;
        var resolved = new Dictionary<string, CardEntity?>(StringComparer.OrdinalIgnoreCase);

        CardEntity? Resolve(string name)
        {
            if (resolved.TryGetValue(name, out var found)) return found;
            return resolved[name] = pool.GetByName(name);
        }

        Card Of(string name)
        {
            var entity = Resolve(name);
            var key = entity?.Name ?? name;
            if (cards.TryGetValue(key, out var card)) return card;
            var (status, reason, proof) = Inspect(key, entity);
            CardWork? work = null;
            if (status != Coverage.Playable)
            {
                var gates = new HashSet<string>(IssueIds(reason), StringComparer.Ordinal);
                var lines = new List<LineWork>();
                var open = proof?.Lines;
                var checkCharacteristics = proof is not null && (open!.Count == 0 || open.Contains(0));
                foreach (var line in catalog.Index.Lines.GetValueOrDefault(key, []).GroupBy(l => l.Line))
                {
                    if (proof is null || (open!.Count > 0 && !open.Contains(line.Key))) continue;
                    var members = line.Select(l => rows[l.Row]).DistinctBy(r => r.Id).ToArray();
                    foreach (var row in members) gates.UnionWith(dependencies.GetValueOrDefault(row.Id, []));
                    if (members.All(r => r.Status == AbilityCatalog.FamilyProved)) continue;
                    var rowIds = members.Where(r => r.Status != AbilityCatalog.FamilyProved)
                        .Select(r =>
                        {
                            var id = rowUnits[r.Id];
                            return ranked.Contains(id) ? id : "one-off:" + r.Id;
                        }).Distinct(StringComparer.Ordinal).ToArray();
                    lines.Add(new LineWork(line.Key, rowIds, [.. nodesByLine[(key, line.Key)].Distinct(StringComparer.Ordinal)]));
                }
                if (entity is null) gates.Add("one-off: add card to pool");
                else if (lines.Count == 0 && gates.Count == 0) gates.Add("one-off: verify card and finish its record");
                else if (reason != proof?.Reason && gates.Count == 0 && status == Coverage.BuiltInPart
                    && !UnsupportedSpells.Contains(key))
                    gates.Add("one-off: resolve engine refusal");
                work = new CardWork([.. lines], [.. gates.Order(StringComparer.Ordinal)], checkCharacteristics);
            }
            return cards[key] = new Card(key, status, reason, work);
        }

        var popular = demand.Where(d => !IsBasic(FrontType(Resolve(d.Name), d.Type)))
            .Select(d => new RankedCard(d.Rank, IsCommander(Resolve(d.Name), d.Type), Of(d.Name)))
            .DistinctBy(d => d.Card.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var byDeck = decks.Select(d => (Deck: d, Cards: d.Cards.Concat(d.Commanders)
            .Where(n => !IsBasic(FrontType(Resolve(n), null))).Select(Of).DistinctBy(c => c.Name).ToArray())).ToArray();
        var deckCards = byDeck.SelectMany(d => d.Cards).ToLookup(c => c.Name, StringComparer.Ordinal);
        var positions = popular.Select((p, i) => (p, i)).ToDictionary(x => x.p.Card.Name, StringComparer.Ordinal);
        var scoringCards = popular.Take(Cuts[^1]).Select(p => p.Card).Concat(deckCards.Select(g => g.First()))
            .Where(c => c.Work is not null).DistinctBy(c => c.Name).OrderBy(c => c.Name, StringComparer.Ordinal)
            .Select(c => (Work: c.Work!, Rank: positions.GetValueOrDefault(c.Name), DeckCount: deckCards[c.Name].Count())).ToArray();

        Score[] OrderUnits(IReadOnlySet<string> landed)
        {
            var scores = units.ToDictionary(u => u.Id, u => new Score(u), StringComparer.Ordinal);
            foreach (var (work, entry, deckCount) in scoringCards)
            {
                var (pop, position) = entry;
                foreach (var (id, completes, share) in work.Credit(ranked, landed))
                    scores[id].Add(completes, share, deckCount, pop?.Rank, pop is null ? null : position);
            }
            return [.. scores.Values.OrderByDescending(s => s.DeckCompletes).ThenByDescending(s => s.DeckShare)
                .ThenByDescending(s => s.PopularCompletes).ThenByDescending(s => s.PopularShare).ThenBy(s => s.Unit.Rank)];
        }

        var ordered = OrderUnits(NoUnits);
        var unitsById = units.ToDictionary(u => u.Id, StringComparer.Ordinal);

        var text = new StringBuilder();
        void Row(params object[] columns) => text.Append('|').AppendJoin('|', columns.Select(v =>
            " " + (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Replace("|", "\\|").ReplaceLineEndings(" ") + " ")).AppendLine("|");
        void Divider(int columns) => Row(Enumerable.Repeat<object>("---", columns).ToArray());
        void CoverageRow(string label, IEnumerable<Card> group)
        {
            var counts = group.ToLookup(c => c.Status);
            Row(label, counts.Sum(g => g.Count()), counts[Coverage.Playable].Count(), counts[Coverage.BuiltNotProved].Count(),
                counts[Coverage.NoDefinition].Count(), counts[Coverage.BuiltInPart].Count());
        }

        text.AppendLine("## Commander coverage").AppendLine();
        Row("Cohort", "Cards", "Playable", "Built, not proved", "No definition", "Built in part or other");
        Divider(6);
        foreach (var limit in Cuts) CoverageRow($"Commander top {limit}", popular.Take(limit).Select(p => p.Card));
        var commanders = popular.Where(p => p.Commander).Select(p => p.Card).ToArray();
        foreach (var limit in Cuts) CoverageRow($"Legendary creatures top {limit}", commanders.Take(limit));
        CoverageRow("Legendary creatures, all ranked", commanders);
        if (decks.Length > 0) CoverageRow($"Target decks ({decks.Length})", deckCards.Select(g => g.First()));
        text.AppendLine().AppendLine("Basic lands are excluded. The legendary creature cohort uses the front face.");
        var unknownTypes = demand.Count(d => d.Type is null && Resolve(d.Name) is null);
        if (unknownTypes > 0) text.AppendLine($"{unknownTypes} demand names lack a pool entry or input type for the legendary creature cohort.");

        var unplayable = popular.Take(1_000).Where(p => p.Card.Work is not null).ToArray();
        var shared = unplayable.Count(p => !p.Card.Work!.NeedsOneOff(ranked));
        text.AppendLine().AppendLine("## Work left in the Commander top 1000").AppendLine();
        Row("Playable", "Wholly shared among remaining wordings or mechanisms", "With one-off work");
        Divider(3);
        Row(Math.Min(1_000, popular.Length) - unplayable.Length, shared, unplayable.Length - shared);
        var targets = decks.Length == 0
            ? popular.Take(planTop).ToDictionary(p => p.Card.Name, _ => 1, StringComparer.Ordinal)
            : deckCards.ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var planningDecks = byDeck.Select(d => new CatalogNodePlan.Deck(d.Deck.Name, [.. d.Cards.Select(c => c.Name)])).ToArray();
        CatalogNodePlan.Write(catalog, dependencies, targets, planningDecks, pilot, text, Row, Divider);

        text.AppendLine().AppendLine("## Top 20 by demand and today's catalog order").AppendLine();
        text.AppendLine("Impact shows cards completed / fractional share. Deck columns count one copy per deck. "
            + "Completion projects full printed-text coverage and assumes the standard per-card checks pass. "
            + "A catalog unit with a separate mechanism gate earns share but cannot close the gated card on its own.").AppendLine();
        Row("Rank", "Demand unit", "Current rank", "Deck impact", "Top 100", "Top 1000", "Top 2000",
            "Current unit", "Pool completes", "Pool share");
        Divider(10);
        for (var i = 0; i < Math.Min(20, ordered.Length); i++)
        {
            var s = ordered[i];
            var u = units[i];
            Row(i + 1, Label(s.Unit), s.Unit.Rank, Impact(s.DeckCompletes, s.DeckShare), Impact(s.Completes[0], s.Share[0]),
                Impact(s.Completes[1], s.Share[1]), Impact(s.Completes[2], s.Share[2]), Label(u), u.PoolCompletes, u.PoolShare);
        }

        if (decks.Length > 0)
        {
            text.AppendLine().AppendLine("## Cards left per deck").AppendLine();
            Row("Deck", "Set", "Release", "Commanders", "Cards", "Left");
            Divider(6);
            foreach (var (deck, members) in byDeck.OrderBy(d => d.Cards.Count(c => c.Work is not null)))
                Row(deck.Name, deck.Code, deck.Date, string.Join(", ", deck.Commanders), members.Length, members.Count(c => c.Work is not null));

            text.AppendLine().AppendLine("## Earlier whole-wording shortlist for comparison").AppendLine();
            text.AppendLine("The forecast assumes the pilot delivers the combat-keyword and tap-for-mana families (#5382). "
                + "Each step is ranked again against the work still open.").AppendLine();
            Row("Step", "Unit", "Remaining deck impact", "Cards newly covered", "Decks newly covered", "Closest deck cards left", "Declared dependencies");
            Divider(7);
            var landed = PilotFamilies.ToHashSet(StringComparer.Ordinal);
            var covered = deckCards.Select(g => g.First()).Where(c => c.Work is null || c.Work.CoveredBy(landed))
                .Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            var ready = Enumerable.Range(0, byDeck.Length).Where(i => byDeck[i].Cards.All(c => covered.Contains(c.Name))).ToHashSet();
            for (var step = 1; step <= 10; step++)
            {
                var s = OrderUnits(landed).FirstOrDefault(s => s.DeckShare > 0);
                if (s is null) break;
                landed.Add(s.Unit.Id);
                var newlyCovered = deckCards.Select(g => g.First()).Count(c => c.Work?.CoveredBy(landed) == true && covered.Add(c.Name));
                var newlyReady = Enumerable.Range(0, byDeck.Length)
                    .Where(i => !ready.Contains(i) && byDeck[i].Cards.All(c => covered.Contains(c.Name))).ToArray();
                ready.UnionWith(newlyReady);
                Row(step, Label(s.Unit), Impact(s.DeckCompletes, s.DeckShare), newlyCovered,
                    newlyReady.Length == 0 ? "—" : string.Join(", ", newlyReady.Select(i => byDeck[i].Deck.Name)),
                    byDeck.Min(d => d.Cards.Count(c => !covered.Contains(c.Name))),
                    string.Join(", ", unitDependencies[s.Unit.Id].SelectMany(d => d).Distinct().Order(StringComparer.Ordinal)));
            }
        }

        text.AppendLine().AppendLine("## All units in demand order").AppendLine();
        Row("Rank", "Current rank", "Unit", "Kind", "Owner", "Deck impact", "Top 100", "Top 1000", "Top 2000");
        Divider(9);
        for (var i = 0; i < ordered.Length; i++)
        {
            var s = ordered[i];
            Row(i + 1, s.Unit.Rank, Label(s.Unit), s.Unit.Kind, s.Unit.Owner, Impact(s.DeckCompletes, s.DeckShare),
                Impact(s.Completes[0], s.Share[0]), Impact(s.Completes[1], s.Share[1]), Impact(s.Completes[2], s.Share[2]));
        }

        text.AppendLine().AppendLine("## Blockers for unplayable cards in the Commander top 1000").AppendLine();
        Row("Rank", "Card", "Engine refusal", "Remaining work");
        Divider(4);
        var wordings = catalog.Rows.ToDictionary(r => "one-off:" + r.Id, r => r.Text, StringComparer.Ordinal);
        var nodeWordings = catalog.Nodes.ToDictionary(n => "one-off:" + n.Id, n => n.Reading, StringComparer.Ordinal);
        foreach (var p in unplayable)
        {
            var work = p.Card.Work!;
            string Describe(string id, IReadOnlyDictionary<string, string> oneOffs) => unitsById.TryGetValue(id, out var unit)
                ? (id.StartsWith("family:", StringComparison.Ordinal) ? "unproved family " : "unread wording ") + Label(unit)
                : $"{id} · {oneOffs[id]}";
            var blockers = work.Gates.Select(g => g.StartsWith('#') ? "mechanism item " + g : g)
                .Concat(work.CheckCharacteristics ? ["verify characteristics (line 0)"] : Array.Empty<string>())
                .Concat(work.Lines.Select(l => $"line {l.Number}: {string.Join(", ", l.Rows.Select(id => Describe(id, wordings)))} / nodes: {string.Join(", ", l.Nodes.Select(id => Describe(id, nodeWordings)))}"));
            Row(p.Rank, p.Card.Name, p.Card.Reason, string.Join("; ", blockers));
        }
        return text.ToString();
    }

    internal static string[] IssueIds(string text) => [.. Issue.Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal)];

    private static string RowUnit(AbilityCatalog.Row row) => row.Family switch
    {
        AbilityCatalog.Unique => "one-off:" + row.Id,
        _ when row.Family.StartsWith("candidate:", StringComparison.Ordinal) => "row:" + row.Id,
        _ => "family:" + row.Family,
    };

    private static string FrontType(CardEntity? card, string? supplied) =>
        (supplied ?? card?.Faces.FirstOrDefault()?.TypeLine ?? card?.TypeLine ?? "").Split(" // ", 2)[0];

    private static bool IsBasic(string type)
    {
        var parsed = TypeLineParser.Parse(type);
        return parsed.Types.Contains(CardType.Land) && parsed.Supertypes.Contains(CardSupertype.Basic);
    }

    private static bool IsCommander(CardEntity? card, string? supplied)
    {
        var parsed = TypeLineParser.Parse(FrontType(card, supplied));
        return parsed.Types.Contains(CardType.Creature) && parsed.Supertypes.Contains(CardSupertype.Legendary)
            && (card is null || DeckValidator.CanBeCommander(card));
    }

    private static string Label(Unit unit) => unit.Id + " · " + unit.Text;
    private static string Impact(int completes, double share) => FormattableString.Invariant($"{completes} / {share:0.000}");
}
