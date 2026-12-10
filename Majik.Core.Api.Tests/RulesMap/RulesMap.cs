using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Majik.Core.Api.Tests.RulesMap;

/// <summary>
/// #5370 — the Comprehensive Rules map: for each rule of sections 1 to 9, which engine
/// types cite it, whether a real-game test cites it too, and which board item owns the gap.
/// Generated from the code and from <c>rule-owners.tsv</c>; the guard test fails when
/// <c>rules-map.tsv</c> differs. What "cited" does and does not prove is in README.md.
/// Rule NUMBERS only: the rules text is not in this repository.
/// </summary>
public static partial class RulesMap
{
    public const string UpdateVariable = "MAJIK_UPDATE_RULES_MAP";

    /// <summary>Names a file to write the inventory (what cites what, and the numbers that are no rule) to.</summary>
    public const string InventoryVariable = "MAJIK_RULES_MAP_INVENTORY";

    public const string NotStarted = "not started";
    public const string CitedElsewhere = "cited elsewhere";
    public const string TestedOnly = "tested only";
    public const string Implemented = "implemented";
    public const string Proved = "proved in a game";

    public const string Header = "rule\tstatus\tmechanism\towner";
    public const string OwnersHeader = "rules\towner\tnote";

    /// <summary>At most this many engine types are named in a row: those with the most citing lines, then by name.</summary>
    public const int MechanismsShown = 3;

    public static string Folder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private static string RepositoryRoot() => Path.GetFullPath(Path.Combine(Folder(), "..", ".."));

    // ---- the rule list ---------------------------------------------------------

    /// <summary>The numbers of a rule list file (<c>rule-numbers.txt</c>), in file order.</summary>
    public static IReadOnlyList<string> ParseRuleNumbers(string text) =>
        [.. text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))];

    // ---- citations -------------------------------------------------------------

    private const string Number = @"[1-9]\d\d\.\d+[a-z]{0,2}(?![a-z])";

    // One citation: a marker (CR, rule, rules, SBA, §) and the numbers after it, joined by
    // commas, slashes, "and", "or" or dashes; "704.5a-c" and "603.6a/b" name letters.
    private static readonly Regex Citation = new(
        $@"(?<![A-Za-z0-9])(?:CR|rules?|SBA|§)\s*:?\s*(?<list>{Number}(?:[–/-][a-z](?![A-Za-z0-9]))?" +
        $@"(?:\s*(?:,|;|/|&|–|—|-|\band\b|\bor\b)\s*(?:(?:CR|rules?)\s*)?{Number}(?:[–/-][a-z](?![A-Za-z0-9]))?)*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Item = new(
        @"(?<number>[1-9]\d\d\.\d+)(?<letters>[a-z]{0,2})(?:(?<sep>[–/-])(?<last>[a-z])(?![A-Za-z0-9]))?",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // A test name: Rule613_8a_..., CR704_5j, SBA_704_5.
    private static readonly Regex NameCitation = new(
        @"(?<![A-Za-z0-9])(?:CR|Rule|SBA)_?(?<a>[1-9]\d\d)_(?<b>\d+)(?<letters>[a-z]{0,2})(?![a-z])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The rule numbers a line cites, whether or not they are rules.</summary>
    public static IEnumerable<string> CitedIn(string line)
    {
        // The cheap test first: nearly every line cites nothing.
        if (line.IndexOfAny(['.', '_']) < 0) yield break;
        foreach (Match citation in Citation.Matches(line))
        {
            foreach (Match item in Item.Matches(citation.Groups["list"].Value))
            {
                var number = item.Groups["number"].Value;
                var letters = item.Groups["letters"].Value;
                var last = item.Groups["last"].Value;
                if (last.Length == 0 || letters.Length != 1)
                {
                    yield return number + letters;
                    continue;
                }

                if (item.Groups["sep"].Value == "/")
                {
                    yield return number + letters;
                    yield return number + last;
                    continue;
                }

                for (var c = letters[0]; c <= last[0]; c++) yield return number + c;
            }
        }

        foreach (Match name in NameCitation.Matches(line))
            yield return $"{name.Groups["a"].Value}.{name.Groups["b"].Value}{name.Groups["letters"].Value}";
    }

    // ---- types -----------------------------------------------------------------

    private static readonly Regex TypeDeclaration = new(
        @"^(?<indent>\s*)(?:\[[^\]]*\]\s*)*(?:(?:public|internal|protected|private|static|sealed|abstract|partial|readonly|unsafe|file|ref|new)\s+)*" +
        @"(?:class|struct|interface|enum|record(?:\s+(?:class|struct))?)\s+(?<name>[A-Za-z_]\w*)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The outermost types a file declares, with the line of each. A comment above a type
    /// belongs to the type below it; any other line to the type above it.
    /// </summary>
    public static IReadOnlyList<(int Line, string Name)> OutermostTypes(string[] lines)
    {
        var all = new List<(int Line, string Name, int Indent)>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = TypeDeclaration.Match(lines[i]);
            if (m.Success) all.Add((i, m.Groups["name"].Value, m.Groups["indent"].Length));
        }

        if (all.Count == 0) return [];
        var outer = all.Min(t => t.Indent);
        return [.. all.Where(t => t.Indent == outer).Select(t => (t.Line, t.Name))];
    }

    /// <summary>The outermost type that the line <paramref name="at"/> of the file belongs to.</summary>
    public static string TypeAt(string[] lines, IReadOnlyList<(int Line, string Name)> types, int at, string fallback)
    {
        if (types.Count == 0) return fallback;
        var next = at;
        while (next < lines.Length && IsCommentOrAttribute(lines[next])) next++;
        foreach (var t in types)
            if (t.Line == next) return t.Name;
        var above = types.LastOrDefault(t => t.Line <= at);
        return above.Name ?? types[0].Name;
    }

    private static bool IsCommentOrAttribute(string line)
    {
        var t = line.TrimStart();
        return t.Length == 0 || t.StartsWith("//", StringComparison.Ordinal) || t.StartsWith('[')
            || t.StartsWith("/*", StringComparison.Ordinal) || t.StartsWith('*');
    }

    // ---- the files -------------------------------------------------------------

    public enum Kind
    {
        /// <summary>Not scanned.</summary>
        None,
        /// <summary>An engine type: Majik.Core and Majik.Core.Api, but not a card's factory.</summary>
        Engine,
        /// <summary>A card definition (the factories under CardData/Factories).</summary>
        Card,
        /// <summary>The bot.</summary>
        Bot,
        /// <summary>A test file.</summary>
        Test,
    }

    private static readonly string[] ScannedFolders =
        ["Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.Core.Tests", "Majik.Core.Api.Tests", "Majik.Bot.Tests"];

    /// <summary>What a file of the repository is (a path from the repository root, forward slashes).</summary>
    public static Kind KindOf(string path)
    {
        if (path.StartsWith("Majik.Core.Api.Tests/RulesMap/", StringComparison.Ordinal)) return Kind.None;
        if (path.StartsWith("Majik.Core/CardData/Factories/", StringComparison.Ordinal)) return Kind.Card;
        if (path.StartsWith("Majik.Core/", StringComparison.Ordinal)
            || path.StartsWith("Majik.Core.Api/", StringComparison.Ordinal)) return Kind.Engine;
        if (path.StartsWith("Majik.Bot/", StringComparison.Ordinal)) return Kind.Bot;
        if (path.StartsWith("Majik.Core.Tests/", StringComparison.Ordinal)
            || path.StartsWith("Majik.Core.Api.Tests/", StringComparison.Ordinal)
            || path.StartsWith("Majik.Bot.Tests/", StringComparison.Ordinal)) return Kind.Test;
        return Kind.None;
    }

    /// <summary>
    /// Whether a test file plays a real game: it holds tests, and it is in the project whose
    /// tests play through the facade, or it builds a game with the test harness.
    /// </summary>
    public static bool PlaysAGame(string path, string text) =>
        (text.Contains("[Fact", StringComparison.Ordinal) || text.Contains("[Theory", StringComparison.Ordinal))
        && (path.StartsWith("Majik.Core.Api.Tests/", StringComparison.Ordinal)
            || text.Contains("TestGame", StringComparison.Ordinal)
            || text.Contains("GameBuilder", StringComparison.Ordinal)
            || text.Contains("GameFacade", StringComparison.Ordinal));

    /// <summary>What the scan found for each number that any file cites.</summary>
    public sealed class Inventory
    {
        /// <summary>For each rule, the engine types that cite it and the lines of each that do.</summary>
        public Dictionary<string, Dictionary<string, int>> EngineTypes { get; } = new(StringComparer.Ordinal);
        public HashSet<string> GameTests { get; } = new(StringComparer.Ordinal);
        public HashSet<string> OtherTests { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Cards { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Bot { get; } = new(StringComparer.Ordinal);
        public int Files { get; set; }

        public IEnumerable<string> Everything =>
            EngineTypes.Keys.Concat(GameTests).Concat(OtherTests).Concat(Cards).Concat(Bot).Distinct(StringComparer.Ordinal);
    }

    /// <summary>The scan of the repository at <paramref name="root"/> (default: this one).</summary>
    public static Inventory Scan(string? root = null)
    {
        root ??= RepositoryRoot();
        var files = ScannedFolders
            .Select(f => Path.Combine(root, f))
            .Where(Directory.Exists)
            .SelectMany(Sources)
            .Select(p => (Full: p, Relative: Path.GetRelativePath(root, p).Replace('\\', '/')))
            .Where(f => KindOf(f.Relative) != Kind.None)
            .OrderBy(f => f.Relative, StringComparer.Ordinal)
            .ToList();

        var found = new ConcurrentBag<FileFinding>();
        Parallel.ForEach(files, f => found.Add(Read(f.Full, f.Relative)));

        var inventory = new Inventory { Files = files.Count };
        foreach (var f in found)
        {
            foreach (var number in f.Numbers)
            {
                switch (f.Kind)
                {
                    case Kind.Engine:
                        if (!inventory.EngineTypes.TryGetValue(number.Key, out var types))
                            inventory.EngineTypes[number.Key] = types = new Dictionary<string, int>(StringComparer.Ordinal);
                        foreach (var (type, lines) in number.Value) types[type] = types.GetValueOrDefault(type) + lines;
                        break;
                    case Kind.Card: inventory.Cards.Add(number.Key); break;
                    case Kind.Bot: inventory.Bot.Add(number.Key); break;
                    default: (f.PlaysAGame ? inventory.GameTests : inventory.OtherTests).Add(number.Key); break;
                }
            }
        }

        return inventory;
    }

    private static IEnumerable<string> Sources(string folder) =>
        Directory.EnumerateFiles(folder, "*.cs", new EnumerationOptions { RecurseSubdirectories = true })
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private sealed record FileFinding(Kind Kind, bool PlaysAGame, Dictionary<string, Dictionary<string, int>> Numbers);

    private static FileFinding Read(string full, string relative)
    {
        var kind = KindOf(relative);
        var text = File.ReadAllText(full);
        var lines = text.Split('\n');
        var numbers = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var types = kind == Kind.Engine ? OutermostTypes(lines) : [];
        var fallback = Path.GetFileNameWithoutExtension(relative);
        for (var i = 0; i < lines.Length; i++)
        {
            foreach (var number in CitedIn(lines[i]))
            {
                if (!numbers.TryGetValue(number, out var set)) numbers[number] = set = new Dictionary<string, int>(StringComparer.Ordinal);
                if (kind == Kind.Engine)
                {
                    var type = TypeAt(lines, types, i, fallback);
                    set[type] = set.GetValueOrDefault(type) + 1;
                }
            }
        }

        return new FileFinding(kind, kind == Kind.Test && PlaysAGame(relative, text), numbers);
    }

    // ---- owners ----------------------------------------------------------------

    /// <summary>One row of rule-owners.tsv.</summary>
    public sealed record OwnerRow(string Rules, string Owner, string Note);

    public static IReadOnlyList<OwnerRow> ParseOwners(string text) =>
        [.. text.Split('\n').Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'))
            .Where(c => c[0] != "rules")
            .Select(c => new OwnerRow(c[0].Trim(), c.Length > 1 ? c[1].Trim() : "", c.Length > 2 ? c[2].Trim() : ""))];

    /// <summary>
    /// The rules an owners row names: one rule and its lettered subrules ("704.5": 704.5 and
    /// 704.5a to 704.5z), a section ("612": every rule 612.x), or a range of the list ("A-B"). Empty
    /// and a problem when a number named is not in the list.
    /// </summary>
    public static (IReadOnlyList<string> Rules, string? Problem) Named(string key, IReadOnlyList<string> list)
    {
        var parts = key.Split('-');
        if (parts.Length == 2)
        {
            var from = IndexOf(list, parts[0]);
            var to = IndexOf(list, parts[1]);
            if (from < 0) return ([], $"{parts[0]} is not a rule");
            if (to < 0) return ([], $"{parts[1]} is not a rule");
            if (to < from) return ([], $"{key} runs backwards");
            return ([.. list.Skip(from).Take(to - from + 1)], null);
        }

        if (parts.Length != 1) return ([], $"\"{key}\" is neither a rule, a section nor a range");
        if (Regex.IsMatch(key, @"^[1-9]\d\d$"))
        {
            var section = list.Where(r => r.StartsWith(key + ".", StringComparison.Ordinal)).ToList();
            return section.Count == 0 ? ([], $"{key} is not a section of the list") : (section, null);
        }

        if (IndexOf(list, key) < 0) return ([], $"{key} is not a rule");
        return ([.. list.Where(r => r == key || (r.StartsWith(key, StringComparison.Ordinal) && IsLetters(r, key.Length)))], null);
    }

    private static int IndexOf(IReadOnlyList<string> list, string number)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i] == number) return i;
        return -1;
    }

    private static bool IsLetters(string rule, int from) => rule.Length > from && rule.Skip(from).All(char.IsAsciiLetterLower);

    /// <summary>What is wrong with the owners file: a name that is not in the rule list, a missing owner.</summary>
    public static IReadOnlyList<string> OwnerProblems(IReadOnlyList<OwnerRow> owners, IReadOnlyList<string> list)
    {
        var problems = new List<string>();
        foreach (var row in owners)
        {
            var (_, problem) = Named(row.Rules, list);
            if (problem is not null) problems.Add($"rule-owners.tsv: {row.Rules}\t{row.Owner}: {problem}");
            if (!Regex.IsMatch(row.Owner, @"^[A-Za-z0-9._/-]*#\d+$"))
                problems.Add($"rule-owners.tsv: {row.Rules}: the owner \"{row.Owner}\" is not an item (#1234 or repo#1234)");
        }

        return problems;
    }

    // ---- the table ---------------------------------------------------------------

    public sealed record Row(string Rule, string Status, string Mechanism, string Owner);

    /// <summary>The status of a rule from what cites it.</summary>
    public static string StatusOf(string rule, Inventory inventory)
    {
        var engine = inventory.EngineTypes.ContainsKey(rule);
        var game = inventory.GameTests.Contains(rule);
        if (engine && game) return Proved;
        if (engine) return Implemented;
        if (game) return TestedOnly;
        return inventory.Cards.Contains(rule) || inventory.Bot.Contains(rule) || inventory.OtherTests.Contains(rule)
            ? CitedElsewhere
            : NotStarted;
    }

    public static IReadOnlyList<Row> Build(IReadOnlyList<string> list, IReadOnlyList<OwnerRow> owners, Inventory inventory)
    {
        var ownersOf = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var row in owners)
        {
            foreach (var rule in Named(row.Rules, list).Rules)
            {
                if (!ownersOf.TryGetValue(rule, out var set))
                    ownersOf[rule] = set = new SortedSet<string>(Comparer<string>.Create(OwnerOrder));
                set.Add(row.Owner);
            }
        }

        return [.. list.Select(rule =>
        {
            var status = StatusOf(rule, inventory);
            var types = inventory.EngineTypes.TryGetValue(rule, out var t)
                ? t.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key).ToList()
                : [];
            var mechanism = string.Join("; ", types.Take(MechanismsShown)) + (types.Count > MechanismsShown ? "; ..." : "");
            // An owner is named for a gap: a proved rule has none to name.
            var owner = status != Proved && ownersOf.TryGetValue(rule, out var o) ? string.Join("; ", o) : "";
            return new Row(rule, status, mechanism, owner);
        })];
    }

    private static int OwnerOrder(string a, string b)
    {
        var na = long.TryParse(a[(a.LastIndexOf('#') + 1)..], out var x) ? x : long.MaxValue;
        var nb = long.TryParse(b[(b.LastIndexOf('#') + 1)..], out var y) ? y : long.MaxValue;
        var byNumber = na.CompareTo(nb);
        return byNumber != 0 ? byNumber : string.CompareOrdinal(a, b);
    }

    public static string Format(IReadOnlyList<Row> rows)
    {
        var text = new StringBuilder(Header).Append('\n');
        foreach (var r in rows) text.Append(r.Rule).Append('\t').Append(r.Status).Append('\t').Append(r.Mechanism).Append('\t').Append(r.Owner).Append('\n');
        return text.ToString();
    }

    /// <summary>
    /// The inventory as text: how many rules each kind of file cites, the rules by who
    /// cites them, and the numbers cited that are no rule of the list.
    /// </summary>
    public static string Describe(IReadOnlyList<string> list, Inventory inventory)
    {
        var rules = new HashSet<string>(list, StringComparer.Ordinal);
        int Count(IEnumerable<string> numbers) => numbers.Count(rules.Contains);
        var engine = inventory.EngineTypes.Keys.ToHashSet(StringComparer.Ordinal);
        var tests = inventory.GameTests.Concat(inventory.OtherTests).ToHashSet(StringComparer.Ordinal);
        var text = new StringBuilder();
        text.AppendLine($"files scanned\t{inventory.Files}");
        text.AppendLine($"rules in the list\t{list.Count}");
        text.AppendLine($"rules cited by engine types\t{Count(engine)}");
        text.AppendLine($"rules cited by card definitions\t{Count(inventory.Cards)}");
        text.AppendLine($"rules cited by the bot\t{Count(inventory.Bot)}");
        text.AppendLine($"rules cited by real-game tests\t{Count(inventory.GameTests)}");
        text.AppendLine($"rules cited by other tests\t{Count(inventory.OtherTests)}");
        text.AppendLine($"rules cited by an engine type and a real-game test\t{Count(engine.Intersect(inventory.GameTests))}");
        text.AppendLine($"rules cited by an engine type and no test of any kind\t{Count(engine.Except(tests))}");
        text.AppendLine($"rules cited by a test and no engine type\t{Count(tests.Except(engine))}");
        text.AppendLine($"rules cited by nothing\t{list.Count(r => StatusOf(r, inventory) == NotStarted)}");
        var unlisted = inventory.Everything.Where(n => !rules.Contains(n)).Order(StringComparer.Ordinal).ToList();
        text.AppendLine($"numbers cited that are no rule of the list\t{unlisted.Count}");
        foreach (var n in unlisted) text.AppendLine($"  {n}");
        return text.ToString();
    }
}
