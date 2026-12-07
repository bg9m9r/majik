using System.Text;
using Majik.Bot.Tests.FullGameGate;

namespace Majik.Bot.Tests.Invariants;

/// <summary>One allow-list key over a set of games.</summary>
public sealed record InvariantRow(string Rule, string Key, int Instances, int Games, GateGame Example, InvariantViolation ExampleViolation)
{
    public override string ToString() => $"{Key}: {Instances}x in {Games} games, e.g. {Example} {ExampleViolation}";
}

/// <summary>
/// The report-only verdict on the invariants (#4465): violations by rule and
/// key, each with the game and step to replay it, against
/// <see cref="InvariantAllowList"/>. Nothing here fails a run.
/// </summary>
public static class InvariantReport
{
    /// <summary>One row per key. The example is the earliest violation (then the
    /// first game by name), the shortest game to replay.</summary>
    public static IReadOnlyList<InvariantRow> Rows(IEnumerable<GateGameResult> results) => results
        .SelectMany(r => r.Violations.Select(v => (r.Game, Violation: v)))
        .GroupBy(x => x.Violation.Key)
        .Select(g =>
        {
            var example = g.OrderBy(x => x.Violation.Turn).ThenBy(x => x.Game.ToString(), StringComparer.Ordinal).First();
            return new InvariantRow(example.Violation.Rule, g.Key, g.Count(),
                g.Select(x => x.Game).Distinct().Count(), example.Game, example.Violation);
        })
        .OrderBy(r => r.Key, StringComparer.Ordinal)
        .ToList();

    /// <summary>A line per rule (every catalogued rule, zero included), then a line per key.</summary>
    public static IReadOnlyList<string> Lines(IReadOnlyCollection<GateGameResult> results, string prefix = "")
    {
        var rows = Rows(results);
        var lines = new List<string> { $"{prefix}invariants over {results.Count} games:" };
        var rules = InvariantCatalog.ForOneGame().Select(i => (i.Rule, i.Description))
            .Concat(rows.Where(r => r.Rule == "checker").Select(r => (Rule: "checker", Description: "an invariant threw")).Distinct());
        foreach (var (rule, description) in rules)
        {
            var games = results.Count(r => r.Violations.Any(v => v.Rule == rule));
            var instances = rows.Where(r => r.Rule == rule).Sum(r => r.Instances);
            lines.Add($"{prefix}invariant rule {rule}: {instances} violations in {games} games, {rows.Count(r => r.Rule == rule)} keys ({description})");
        }
        foreach (var row in rows)
            lines.Add($"{prefix}invariant [{Tag(row.Key)}] {row}");
        return lines;
    }

    private static string Tag(string key) =>
        InvariantAllowList.Entries.TryGetValue(key, out var issue) ? $"known #{issue}" : "NEW";

    /// <summary>
    /// Report the gate's invariants against the allow-list: NEW keys become
    /// warnings on the pull request (the step summary and the gate's warnings
    /// file), and listed keys that did not occur are named so the entry is
    /// removed. Neither fails the gate yet.
    /// </summary>
    public static IReadOnlyList<string> AllowListNotes(IReadOnlyCollection<GateGameResult> results)
    {
        var rows = Rows(results);
        var notes = rows.Where(r => !InvariantAllowList.Entries.ContainsKey(r.Key))
            .Select(r => $"NEW invariant violation {r}").ToList();
        notes.AddRange(InvariantAllowList.Entries.Keys.Except(rows.Select(r => r.Key))
            .OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => $"GONE invariant {k} (#{InvariantAllowList.Entries[k]}): remove the entry"));
        return notes;
    }

    public static void Publish(IReadOnlyList<string> notes, string? summaryPath, string? warningsPath)
    {
        if (notes.Count == 0) return;
        if (summaryPath is { Length: > 0 })
        {
            var sb = new StringBuilder("### Full-game gate: invariants (report-only)\n\n");
            foreach (var note in notes) sb.Append("- ").Append(note).Append('\n');
            File.AppendAllText(summaryPath, sb.ToString());
        }
        if (warningsPath is { Length: > 0 }) File.AppendAllLines(warningsPath, notes);
    }
}
