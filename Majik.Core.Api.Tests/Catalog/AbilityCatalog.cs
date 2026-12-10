using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Majik.Core.Api.Tests.DeckCoverage;
using Majik.Core.Api.Tests.Families;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards.Types;
using Records = Majik.Core.Api.Tests.DeckValidation.DeckValidation;

namespace Majik.Core.Api.Tests.Catalog;

/// <summary>
/// #5343 (step L1 of the line-shape proof design, section 9) — the ability
/// catalog: one row for each distinct ability as printed anywhere in the pool,
/// with what is done of it. Generated from the pool, the done records and the
/// family readers; nothing in it is written by hand except
/// <c>catalog-owners.tsv</c>.
/// <para>
/// A row is a printed line (the split the done records use,
/// <see cref="Records.Lines(CardEntity)"/>, line 0 left out) with only the
/// card's own name, numbers and mana costs normalised (<see cref="Normalise"/>).
/// Every other difference is a row of its own. A family sits one level above
/// rows; a row maps to at most one.
/// </para>
/// </summary>
public static class AbilityCatalog
{
    public const string UpdateVariable = "MAJIK_UPDATE_CATALOG";

    public const string NotStarted = "not started";
    public const string Implemented = "implemented";
    public const string ReaderExists = "reader exists";
    public const string FamilyProved = "family proved";
    public const string ProvedOwnTest = "proved (own test)";

    public const string FamiliesMetric = "families proved / cited (not progress)";

    public const string Unique = "unique";
    public const string Unowned = "unowned";

    public static string Folder([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "Majik.Core", "CardData", "Catalog"));

    public const string RowsHeader =
        "row id\trow\tfamily\tkind\trules\tcards\tlines\trecord cards\tproved cards\texamples\tstatus\towner\tdepends on";
    public const string FamiliesHeader = "family\trows\trows done\tcards\tlines\tstatus\towner";
    public const string SummaryHeader = "metric\tdone\ttotal";
    public const string NodesHeader = "node id\tkind\treading\tfamily\tsource\tcards\trecord cards\tcompletes\texamples\tstatus";

    /// <summary>The source of every node reading until the grammar reads a phrase (section 9.1).</summary>
    public const string CrudeSplit = "crude split";

    public sealed record Row(string Id, string Text, string Family, string Kind, int Cards, int Lines,
        int RecordCards, int ProvedCards, string Examples, string Status, string Owner)
    {
        public bool Done => Status is FamilyProved or ProvedOwnTest;
    }

    public sealed record FamilyRow(string Id, int Rows, int RowsDone, int Cards, int Lines, string Status, string Owner);

    /// <summary>One node reading (section 9.1, L3). <c>Completes</c> is the number of cards wholly covered by nodes on
    /// <see cref="CompletesAt"/> or more cards that hold this reading: what proving the reading is worth to them.</summary>
    public sealed record NodeRow(string Id, string Kind, string Reading, string Family, string Source, int Cards,
        int RecordCards, int Completes, string Examples, string Status);

    public sealed record Result(IReadOnlyList<Row> Rows, IReadOnlyList<FamilyRow> Families,
        IReadOnlyList<(string Metric, int Done, int Total)> Summary, IReadOnlyList<NodeRow> Nodes);

    /// <summary>The card count a unit needs to be shared, for the <c>completes</c> column of nodes.tsv.</summary>
    public const int CompletesAt = 3;

    /// <summary>Cards wholly covered by units on at least these many cards (2.3, 2.4).</summary>
    public static readonly int[] Thresholds = [2, 3, 5, 10];

    // ---- normalising --------------------------------------------------------

    private const char Open = '\u0001', Close = '\u0002';

    // One or more mana symbols in a row: a cost ({2}{R}, {X}, {W/P}, {2/W}).
    private static readonly Regex ManaRun = new(@"(?<!\})(?:\{(?:\d+|[WUBRGCSX]|[WUBRGC2]/[WUBRGCP](?:/P)?)\})+", RegexOptions.Compiled);

    // What a mana ability adds is not a cost: "Add {R}{G}", "Add {W} or {U}" keep their symbols.
    private static readonly Regex Produced = new(@"(?<=\b[Aa]dd )(?:\{[^}]+\}|, | or | and )+", RegexOptions.Compiled);

    // Digits, spelled-out numbers ("two", "three") and a bare X are all numbers: "Draw two cards" and "draw three cards" are one row.
    private static readonly Regex Number = new(
        @"(?:\d+|\b(?:one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty)\b|(?<![\w{])X(?![\w}]))(?![^\u0001\u0002]*\u0002)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The row of a printed line: the card's own names, numbers and
    /// mana costs replaced by <c>~</c>, <c>N</c> and <c>{M}</c>.</summary>
    public static string Normalise(string line, IEnumerable<string> ownNames)
    {
        var text = line.Replace('\t', ' ').Trim();
        foreach (var name in ownNames.Where(n => n.Length > 0).Distinct().OrderByDescending(n => n.Length).ThenBy(n => n, StringComparer.Ordinal))
            text = text.Replace(name, "~", StringComparison.Ordinal);
        text = Produced.Replace(text, m => m.Value.Replace('{', Open).Replace('}', Close));
        text = ManaRun.Replace(text, "{M}");
        text = Number.Replace(text, "N");
        return text.Replace(Open, '{').Replace(Close, '}');
    }

    public static string RowId(string row) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row)), 0, 6).ToLowerInvariant();

    // ---- the data -----------------------------------------------------------

    private sealed class Acc(string text)
    {
        public string Text = text;
        public readonly HashSet<string> Cards = new(StringComparer.Ordinal);
        public readonly HashSet<string> RecordCards = new(StringComparer.Ordinal);
        public readonly HashSet<string> ProvedCards = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int> Kinds = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int> Cited = new(StringComparer.Ordinal);
        public readonly HashSet<string> Readers = new(StringComparer.Ordinal);
        public int Lines;
        public bool OwnTest, Family;
    }

    private static readonly Regex Citation = new(@"^family:(?<name>[a-z0-9-]+)\(", RegexOptions.Compiled);

    public static IReadOnlyList<CardEntity> Pool() =>
        EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue);

    public static Result Build()
    {
        var owners = Owners.Read(Path.Combine(Folder(), "catalog-owners.tsv"));
        var records = CardRecords.All;

        // The lines a family reader takes, by (card, line): readers that exist today.
        var readBy = new Dictionary<(string, int), string>();
        foreach (var family in FamilyProofs.LineFamilies)
            foreach (var found in family.All) readBy.TryAdd((found.Card, found.Line), family.Name);

        var rows = new Dictionary<string, Acc>(StringComparer.Ordinal);
        var pool = Pool();
        var cardsDone = 0;
        var lineRows = new List<List<string>>(); // the row texts of each printed line
        var cardRows = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal); // row texts of each card with rules text
        var nodeSplits = new Dictionary<(string Text, string Kind), IReadOnlyList<(string Kind, string Reading)>>();
        var cardNodes = new Dictionary<string, HashSet<(string Kind, string Reading)>>(StringComparer.Ordinal);
        var nodeAcc = new Dictionary<(string Kind, string Reading), (HashSet<string> Cards, HashSet<string> RecordCards)>();
        foreach (var card in pool)
        {
            var record = records.GetValueOrDefault(card.Name);
            var valid = record is not null && string.Equals(record.TextHash, CardRecords.TextHash(card), StringComparison.Ordinal);
            if (CardRecords.Judge(card, record) is null) cardsDone++;
            var names = new[] { card.Name }.Concat(card.Name.Split(" // ")).Concat(card.Faces.Select(f => f.Name)).ToList();
            var spell = IsSpell(card.TypeLine);
            foreach (var (number, printed) in Records.Lines(card))
            {
                if (number == 0) continue;
                var line = StripFacePrefix(printed, card);
                var kind = KindOf(line, spell);
                var texts = Abilities(line).Select(a => Normalise(a, names)).Distinct(StringComparer.Ordinal).ToList();
                lineRows.Add(texts);
                if (!cardRows.TryGetValue(card.Name, out var rowSet)) cardRows[card.Name] = rowSet = new HashSet<string>(StringComparer.Ordinal);
                if (!cardNodes.TryGetValue(card.Name, out var nodeSet)) cardNodes[card.Name] = nodeSet = [];
                foreach (var text in texts)
                {
                    rowSet.Add(text);
                    if (!nodeSplits.TryGetValue((text, kind), out var split)) nodeSplits[(text, kind)] = split = NodeSplitter.Split(text, kind);
                    foreach (var node in split)
                    {
                        nodeSet.Add(node);
                        if (!nodeAcc.TryGetValue(node, out var who)) nodeAcc[node] = who = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
                        who.Cards.Add(card.Name);
                        if (record is not null) who.RecordCards.Add(card.Name);
                    }
                    if (!rows.TryGetValue(text, out var acc)) rows[text] = acc = new Acc(text);
                    acc.Lines++;
                    acc.Cards.Add(card.Name);
                    acc.Kinds[kind] = acc.Kinds.GetValueOrDefault(kind) + 1;
                    if (record is not null) acc.RecordCards.Add(card.Name);
                    if (readBy.TryGetValue((card.Name, number), out var reader)) acc.Readers.Add(reader);
                    var recorded = valid ? record!.Lines.FirstOrDefault(l => l.Line == number) : null;
                    if (recorded is null || !recorded.IsProved) continue;
                    acc.ProvedCards.Add(card.Name);
                    foreach (var proof in recorded.ProvedBy)
                    {
                        if (Citation.Match(proof) is { Success: true } cited)
                        {
                            acc.Family = true;
                            acc.Cited[cited.Groups["name"].Value] = acc.Cited.GetValueOrDefault(cited.Groups["name"].Value) + 1;
                        }
                        else acc.OwnTest = true;
                    }
                }
            }
        }

        var built = new List<Row>(rows.Count);
        var registered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var acc in rows.Values)
        {
            var id = RowId(acc.Text);
            var family = acc.Cited.Count > 0 ? acc.Cited.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).First().Key
                : acc.Readers.Count > 0 ? acc.Readers.OrderBy(r => r, StringComparer.Ordinal).First()
                : acc.Cards.Count >= 2 ? $"candidate:{id}" : Unique;
            if (!family.StartsWith("candidate:", StringComparison.Ordinal) && family != Unique) registered.Add(family);
            var status = acc.Family ? FamilyProved
                : acc.OwnTest ? ProvedOwnTest
                : acc.Readers.Count > 0 ? ReaderExists
                : acc.RecordCards.Count > 0 ? Implemented
                : NotStarted;
            var owner = owners.OwnerOf(id, acc.Text, family) ?? (family == Unique ? "" : Unowned);
            var examples = string.Join(" | ", acc.Cards.OrderBy(c => c, StringComparer.Ordinal).Take(3));
            var kind = acc.Kinds.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal).First().Key;
            built.Add(new Row(id, acc.Text, family, kind, acc.Cards.Count, acc.Lines, acc.RecordCards.Count, acc.ProvedCards.Count, examples, status, owner));
        }
        built.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        owners.ThrowIfStale(built);

        var families = built.GroupBy(r => r.Family.StartsWith("candidate:", StringComparison.Ordinal) ? "candidate" : r.Family, StringComparer.Ordinal)
            .Select(g =>
            {
                var done = g.Count(r => r.Done);
                var real = g.Key is not ("candidate" or Unique);
                // Only a family: line of catalog-owners.tsv owns a family; a row's own owner does not make one.
                var owner = !real ? "" : owners.OwnerOfFamily(g.Key) ?? Unowned;
                var status = !real ? "-" : done == g.Count() ? "family proved" : ReaderExists;
                return new FamilyRow(g.Key, g.Count(), done, g.Sum(r => r.Cards), g.Sum(r => r.Lines), status, owner);
            })
            .OrderBy(f => f.Id, StringComparer.Ordinal).ToList();

        // Headline: rows done out of all rows, with cards and lines next to it. A line is done when every
        // ability on it (each keyword of a keyword list) is a done row.
        var doneRows = built.Where(r => r.Done).Select(r => r.Text).ToHashSet(StringComparer.Ordinal);
        var summary = new List<(string, int, int)>
        {
            ("rows", built.Count(r => r.Done), built.Count),
            ("cards", cardsDone, pool.Count),
            ("lines", lineRows.Count(texts => texts.All(doneRows.Contains)), lineRows.Count),
            ("rows on 2 or more cards", built.Count(r => r.Done && r.Cards >= 2), built.Count(r => r.Cards >= 2)),
        };
        foreach (var kind in built.Select(r => r.Kind).Distinct().OrderBy(k => k, StringComparer.Ordinal))
            summary.Add(($"rows: {kind}", built.Count(r => r.Kind == kind && r.Done), built.Count(r => r.Kind == kind)));
        // Not progress: only the families a record already cites or a reader already reads exist, so this is
        // "proved / cited" of those, however much of the pool no family covers yet.
        var realFamilies = families.Where(f => f.Id is not ("candidate" or Unique)).ToList();
        summary.Add((FamiliesMetric, realFamilies.Count(f => f.Status == "family proved"), realFamilies.Count));

        // L3: the same measure one level down. A card is wholly covered by units on k or more cards when every row
        // (or every node) it holds is on k or more cards; a card without rules text holds none and is not counted.
        var rowCards = built.ToDictionary(r => r.Text, r => r.Cards, StringComparer.Ordinal);
        var nodes = BuildNodes(nodeAcc, cardNodes, pool.Count, summary, cardRows, rowCards);
        return new Result(built, families, summary, nodes);
    }

    private static List<NodeRow> BuildNodes(
        Dictionary<(string Kind, string Reading), (HashSet<string> Cards, HashSet<string> RecordCards)> acc,
        Dictionary<string, HashSet<(string Kind, string Reading)>> cardNodes, int poolSize,
        List<(string, int, int)> summary, Dictionary<string, HashSet<string>> cardRows, Dictionary<string, int> rowCards)
    {
        foreach (var k in Thresholds)
        {
            summary.Add(($"cards wholly covered by rows on {k} or more cards", cardRows.Values.Count(rs => rs.All(r => rowCards[r] >= k)), poolSize));
            summary.Add(($"cards wholly covered by node readings on {k} or more cards", cardNodes.Values.Count(ns => ns.All(n => acc[n].Cards.Count >= k)), poolSize));
        }
        foreach (var k in Thresholds)
            summary.Add(($"node readings on {k} or more cards", acc.Count(a => a.Value.Cards.Count >= k), acc.Count));
        summary.Add(("node readings on one card", acc.Count(a => a.Value.Cards.Count == 1), acc.Count));
        summary.Add(("cards holding a node reading on one card only", cardNodes.Values.Count(ns => ns.Any(n => acc[n].Cards.Count == 1)), poolSize));

        var completes = new Dictionary<(string Kind, string Reading), int>();
        foreach (var held in cardNodes.Values.Where(ns => ns.All(n => acc[n].Cards.Count >= CompletesAt)))
            foreach (var n in held) completes[n] = completes.GetValueOrDefault(n) + 1;

        var list = new List<NodeRow>(acc.Count);
        foreach (var ((kind, reading), who) in acc)
        {
            var id = RowId(kind + "\t" + reading);
            var family = who.Cards.Count >= 2 ? $"candidate:{id}" : Unique;
            var examples = string.Join(" | ", who.Cards.OrderBy(c => c, StringComparer.Ordinal).Take(3));
            // No node reader exists yet: a reading is at most implemented, when a card with a record prints it.
            var status = who.RecordCards.Count > 0 ? Implemented : NotStarted;
            list.Add(new NodeRow(id, kind, reading, family, CrudeSplit, who.Cards.Count, who.RecordCards.Count,
                completes.GetValueOrDefault((kind, reading)), examples, status));
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        return list;
    }

    /// <summary>
    /// The abilities of a printed line: a keyword list ("Flying, lifelink"; CR 702.1) is one ability per keyword,
    /// a "from" tail stays with its keyword ("Protection from red, from blue"); any other line is one ability.
    /// Each keyword is done when the line is proved, since a done record proves the line.
    /// </summary>
    public static IReadOnlyList<string> Abilities(string line)
    {
        var keywords = OracleLines.Classify(line, false).Count(l => l.Kind == LineKind.Keyword && l.Keyword is not null);
        if (keywords < 2) return [line];
        var pieces = new List<string>();
        foreach (var piece in line.TrimEnd('.').Split([", ", "; "], StringSplitOptions.RemoveEmptyEntries))
        {
            if (piece.StartsWith("from ", StringComparison.Ordinal) && pieces.Count > 0) pieces[^1] += ", " + piece;
            else pieces.Add(char.ToUpperInvariant(piece[0]) + piece[1..]);
        }
        return pieces.Count == keywords ? pieces : [line];
    }

    private static bool IsSpell(string typeLine)
    {
        var types = TypeLineParser.Parse(typeLine ?? "").Types;
        return types.Contains(CardType.Instant) || types.Contains(CardType.Sorcery);
    }

    private static string StripFacePrefix(string printed, CardEntity card)
    {
        foreach (var face in card.Faces)
            if (printed.StartsWith(face.Name + ": ", StringComparison.Ordinal)) return printed[(face.Name.Length + 2)..];
        return printed;
    }

    /// <summary>keyword, triggered, activated, static, spell, mana or replacement (section 9.1).</summary>
    public static string KindOf(string line, bool spell)
    {
        var first = OracleLines.Classify(line, spell).FirstOrDefault();
        var kind = first?.Kind switch
        {
            LineKind.Keyword => "keyword",
            LineKind.Mana => "mana",
            LineKind.Activated or LineKind.Loyalty => "activated",
            LineKind.Triggered or LineKind.Chapter => "triggered",
            LineKind.SpellText => "spell",
            _ => "static",
        };
        if (kind is "static" or "spell" && Regex.IsMatch(line, @"\binstead\b|\benters( the battlefield)?( tapped| with|\b)|\bwould\b"))
            return "replacement";
        return kind;
    }

    // ---- the files ----------------------------------------------------------

    public static string FormatRows(Result r) =>
        RowsHeader + "\n" + string.Concat(r.Rows.Select(x => string.Join('\t',
            x.Id, x.Text, x.Family, x.Kind, "", x.Cards.ToString(CultureInfo.InvariantCulture), x.Lines.ToString(CultureInfo.InvariantCulture),
            x.RecordCards.ToString(CultureInfo.InvariantCulture), x.ProvedCards.ToString(CultureInfo.InvariantCulture),
            x.Examples, x.Status, x.Owner, "") + "\n"));

    public static string FormatFamilies(Result r) =>
        FamiliesHeader + "\n" + string.Concat(r.Families.Select(x => string.Join('\t',
            x.Id, x.Rows.ToString(CultureInfo.InvariantCulture), x.RowsDone.ToString(CultureInfo.InvariantCulture),
            x.Cards.ToString(CultureInfo.InvariantCulture), x.Lines.ToString(CultureInfo.InvariantCulture), x.Status, x.Owner) + "\n"));

    public static string FormatNodes(Result r) =>
        NodesHeader + "\n" + string.Concat(r.Nodes.Select(x => string.Join('\t',
            x.Id, x.Kind, x.Reading, x.Family, x.Source, x.Cards.ToString(CultureInfo.InvariantCulture),
            x.RecordCards.ToString(CultureInfo.InvariantCulture), x.Completes.ToString(CultureInfo.InvariantCulture),
            x.Examples, x.Status) + "\n"));

    public static string FormatSummary(Result r) =>
        SummaryHeader + "\n" + string.Concat(r.Summary.Select(x => string.Join('\t', x.Metric,
            x.Done.ToString(CultureInfo.InvariantCulture), x.Total.ToString(CultureInfo.InvariantCulture)) + "\n"));

    // ---- the hand-kept owners -----------------------------------------------

    /// <summary>
    /// <c>catalog-owners.tsv</c>, the one file a person edits: a header, then <c>key TAB owner</c> (a board item such as <c>#5337</c>).
    /// A key is <c>row:&lt;row id&gt;</c>, <c>starts:&lt;text&gt;</c> (rows that begin so)
    /// or <c>family:&lt;id&gt;</c>. The most specific key wins, in that order.
    /// </summary>
    public sealed class Owners
    {
        private readonly List<(string Kind, string Value, string Owner)> _entries = [];

        public static Owners Read(string path)
        {
            var owners = new Owners();
            if (!File.Exists(path)) return owners;
            foreach (var raw in File.ReadAllLines(path))
            {
                if (raw.Length == 0 || raw == "key\towner") continue;
                var cells = raw.Split('\t');
                if (cells.Length != 2 || cells[0].IndexOf(':') < 1)
                    throw new FormatException($"catalog-owners.tsv: '{raw}' is not 'row:<id>|starts:<text>|family:<id> TAB owner'.");
                var colon = cells[0].IndexOf(':');
                owners._entries.Add((cells[0][..colon], cells[0][(colon + 1)..], cells[1]));
            }
            return owners;
        }

        public string? OwnerOf(string id, string text, string family) =>
            _entries.FirstOrDefault(e => e.Kind == "row" && e.Value == id).Owner
            ?? _entries.Where(e => e.Kind == "starts" && text.StartsWith(e.Value, StringComparison.Ordinal))
                .OrderByDescending(e => e.Value.Length).Select(e => e.Owner).FirstOrDefault()
            ?? OwnerOfFamily(family);

        public string? OwnerOfFamily(string family) => _entries.FirstOrDefault(e => e.Kind == "family" && e.Value == family).Owner;

        /// <summary>An entry that matches no row or family is a stale line.</summary>
        public void ThrowIfStale(IReadOnlyList<Row> rows)
        {
            var stale = _entries.Where(e => e.Kind switch
            {
                "row" => !rows.Any(r => r.Id == e.Value),
                "starts" => !rows.Any(r => r.Text.StartsWith(e.Value, StringComparison.Ordinal)),
                "family" => !rows.Any(r => r.Family == e.Value),
                _ => true,
            }).Select(e => $"{e.Kind}:{e.Value}").ToList();
            if (stale.Count > 0)
                throw new InvalidOperationException("catalog-owners.tsv has lines that match no row or family any more: " + string.Join(", ", stale));
        }
    }
}
