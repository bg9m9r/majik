using System.Text.RegularExpressions;

namespace Majik.TestSupport;

/// <summary>
/// #5085 — the generated tables, as <c>scripts/generated-tables.tsv</c> lists
/// them for <c>tools/pr-refresh.sh</c>: a guard takes the command it names in its
/// failure from there.
/// </summary>
public static class GeneratedTables
{
    public const string List = "scripts/generated-tables.tsv";

    /// <summary>What to run when a table of the generator <paramref name="name"/>
    /// no longer matches.</summary>
    public static string HowToRegenerate(string name)
    {
        // name, path, key, judge, switch, project, write, ...
        var row = Ratchet.Rows(Ratchet.Working.Read(List)).FirstOrDefault(r => r[0] == name && r[6] != "-")
            ?? throw new InvalidOperationException($"{List} has no generator \"{name}\"");
        var filter = string.Join('|', row[6].Split(',').Select(test => $"FullyQualifiedName~{test}"));
        return $"regenerate with `{row[4]}=1 tools/test-slot.sh -- dotnet test {row[5]} --filter \"{filter}\"` " +
               "(or `tools/pr-refresh.sh --regenerate <PR>`) and review the diff";
    }

    /// <summary>The column of a registry row that says what ends the table (#5372).</summary>
    public const int EndColumn = 10;

    /// <summary>
    /// The forms an end state takes: <c>permanent</c>, <c>undecided</c>, or
    /// <c>zero by #N[,#M]</c> / <c>deleted with #N[,#M]</c> with the items that bring it about.
    /// </summary>
    public static readonly Regex EndState = new(@"^(permanent|undecided|(zero by|deleted with) #\d+(,#\d+)*)$");

    /// <summary>What is wrong with the end states of <paramref name="rows"/> (the rows of the registry), one line each.</summary>
    public static IReadOnlyList<string> EndStateProblems(IEnumerable<string[]> rows) =>
        rows.Where(r => r.Length <= EndColumn || !EndState.IsMatch(r[EndColumn]))
            .Select(r => $"{r[0]} ({(r.Length > 1 ? r[1] : "")}): " +
                         (r.Length <= EndColumn ? "no end state" : $"\"{r[EndColumn]}\" is not an end state"))
            .ToList();

    /// <summary>
    /// The rows of each table name whose end is <c>undecided</c>. A tree whose registry has no end-state
    /// column counts every row: a table with no end state is as undecided as one that says so.
    /// </summary>
    public static IReadOnlyDictionary<string, int> UndecidedByName(IEnumerable<string[]> rows) =>
        rows.Where(r => r.Length <= EndColumn || r[EndColumn] == "undecided")
            .GroupBy(r => r[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    /// <summary>
    /// A C# listing without the entries <c>["key"] = ...</c> of
    /// <paramref name="keys"/> in the dictionary called
    /// <paramref name="dictionary"/>, one entry to a line. For the lists that
    /// only shrink: a regeneration removes what is no longer true.
    /// </summary>
    public static string WithoutEntries(string source, string dictionary, IReadOnlyCollection<string> keys)
    {
        var starts = keys.Select(k => $"[\"{k.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"]").ToList();
        var opens = new Regex($@"\b{Regex.Escape(dictionary)}\s*=\s*new\b");
        var inside = false;
        var kept = new List<string>();
        foreach (var line in source.Split('\n'))
        {
            if (opens.IsMatch(line)) inside = true;
            else if (line.Trim() == "};") inside = false;
            if (!inside || !starts.Any(s => line.TrimStart().StartsWith(s, StringComparison.Ordinal))) kept.Add(line);
        }

        return string.Join('\n', kept);
    }
}
