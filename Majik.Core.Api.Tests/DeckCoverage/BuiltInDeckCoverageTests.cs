using Majik.TestSupport;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCoverage;

/// <summary>
/// Every card of every built-in deck, judged in a real game
/// (<see cref="DeckCoverage"/>), against the checked-in tables next to this
/// file: <c>deck-coverage.tsv</c> (deck, card, status), <c>card-lines.tsv</c>
/// (each printed ability line: present, absent or cannot tell). The per-deck
/// summary is written to the test output and the CI job summary, not checked
/// in (#4869: its totals changed with every card fix). The test fails when reality
/// differs from the tables in either direction: a card that breaks fails, and
/// a card that starts working fails until the tables are regenerated, so the
/// list of defects can only shrink deliberately. Regenerate with
/// <c>MAJIK_UPDATE_DECK_COVERAGE=1</c>.
/// </summary>
[Trait("Category", "DeckCoverage")]
[Trait("Category", "Guard")]
public class BuiltInDeckCoverageTests(ITestOutputHelper output)
{
    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [Fact]
    [ExpectsContainedFault] // a fault is a card status, recorded in the table
    public async Task EveryBuiltInDeckCard_InARealGame_MatchesTheCheckedInTable()
    {
        var entries = DeckCoverage.Entries();
        var names = entries.Select(e => e.Card).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        DeckCoverage.CrashesTheProcess.Keys.Except(names).Should().BeEmpty("every card listed as crashing the process is in a built-in deck");
        DeckCoverage.CombatOnly.Keys.Except(names).Should().BeEmpty("every card listed as acting only in combat is in a built-in deck");
        // MAJIK_DECK_COVERAGE_ONLY="A|B" plays only those cards and prints their
        // rows; a subset cannot match the checked-in tables, so it neither
        // compares nor writes them.
        var only = Environment.GetEnvironmentVariable("MAJIK_DECK_COVERAGE_ONLY")?.Split('|');
        if (only is not null)
        {
            names = names.Where(only.Contains).ToList();
            entries = entries.Where(e => only.Contains(e.Card)).ToList();
        }
        var results = new ConcurrentDictionary<string, CardResult>();
        var wall = Stopwatch.StartNew();
        using (RealGameProbe.CaptureHandlerFaults())
        {
            await Parallel.ForEachAsync(names, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
                async (name, _) => results[name] = await DeckCoverage.JudgeAsync(name));
        }
        wall.Stop();
        var sorted = new SortedDictionary<string, CardResult>(results, StringComparer.Ordinal);
        output.WriteLine($"DECK COVERAGE cards={names.Count} wall={wall.Elapsed.TotalSeconds:F1}s cores={Environment.ProcessorCount}");
        foreach (var g in sorted.Values.GroupBy(r => r.Status).OrderBy(g => g.Key, StringComparer.Ordinal))
            output.WriteLine($"DECK COVERAGE {g.Key}: {g.Count()}");

        var actual = new Dictionary<string, string>
        {
            ["deck-coverage.tsv"] = DeckCoverage.DeckTable(entries, sorted),
            ["card-lines.tsv"] = DeckCoverage.LineTable(sorted),
        };
        // #4869 — the per-deck totals are derived here, not checked in: every
        // card fix changed them, so every two card fixes conflicted.
        var summary = DeckCoverage.Summary(entries, sorted);
        if (only is null)
        {
            output.WriteLine(summary);
            if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } stepSummary)
                File.AppendAllText(stepSummary, summary + "\n");
        }
        if (only is not null)
        {
            foreach (var line in actual["deck-coverage.tsv"].Split('\n')) output.WriteLine(line);
            return;
        }
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_DECK_COVERAGE") == "1")
        {
            foreach (var (file, text) in actual) File.WriteAllText(Path.Combine(Here(), file), text);
            return;
        }
        foreach (var (file, text) in actual)
        {
            var path = Path.Combine(Here(), file);
            var expected = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : "";
            var gone = expected.Split('\n').Except(text.Split('\n')).ToList();
            var added = text.Split('\n').Except(expected.Split('\n')).ToList();
            foreach (var l in gone.Take(40)) output.WriteLine($"{file} expected: {l}");
            foreach (var l in added.Take(40)) output.WriteLine($"{file} actual:   {l}");
            (gone.Count + added.Count).Should().Be(0,
                $"{file} must match the real game exactly ({gone.Count} checked-in rows differ, {added.Count} new): " +
                "a card that got worse is a regression; one that got better must be recorded: " +
                GeneratedTables.HowToRegenerate("coverage"));
        }
    }
}
