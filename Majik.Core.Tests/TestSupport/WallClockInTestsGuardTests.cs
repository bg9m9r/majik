using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TestSupportGuards;

/// <summary>
/// #5136 — a test that sleeps, waits a fixed time or times itself passes or
/// fails with the load of the machine it runs on. No test project gains such a
/// site: the ones there were are listed in <c>wall-clock-test-sites.tsv</c>,
/// which only shrinks.
/// </summary>
public sealed class WallClockInTestsGuardTests
{
    private const string Table = "Majik.Core.Tests/TestSupport/wall-clock-test-sites.tsv";
    private const string Switch = "MAJIK_UPDATE_WALL_CLOCK_SITES";

    private static readonly (string Kind, Regex Shape)[] Kinds =
    {
        ("sleep", new Regex(@"\bThread\.Sleep\s*\(")),
        // A delay of a length written in place. A named bound that only a hang
        // reaches is not one.
        ("delay", new Regex(@"\bTask\.Delay\s*\(\s*(?:\d|TimeSpan\.From\w+\s*\(\s*\d|new\s+TimeSpan\s*\(\s*\d)")),
        // What a duration assertion is made of. A performance check is Benchmark.Within.
        ("stopwatch", new Regex(@"\bStopwatch\s*\.\s*(?:StartNew|GetTimestamp)\b|\bnew\s+(?:System\.Diagnostics\.)?Stopwatch\b")),
    };

    // The one timer: it asserts only when benchmarks are asked for.
    private const string BenchmarkHelper = "Majik.TestSupport/Benchmark.cs";

    [Fact]
    public void NoNewSiteWaitsOnTheWallClock()
    {
        var found = Scan();
        if (Environment.GetEnvironmentVariable(Switch) == "1")
        {
            File.WriteAllText(Path.Combine(Root(), Table), string.Join('\n',
                new[] { $"# kind\tfile\tcount (#5136; shrink-only; {Switch}=1)" }
                    .Concat(found.OrderBy(kv => kv.Key.Kind, StringComparer.Ordinal).ThenBy(kv => kv.Key.File, StringComparer.Ordinal)
                        .Select(kv => $"{kv.Key.Kind}\t{kv.Key.File}\t{kv.Value}"))) + "\n");
        }

        var listed = Rows(Ratchet.Working.Read(Table));

        found.Where(kv => kv.Value > listed.GetValueOrDefault(kv.Key))
            .Select(kv => $"{kv.Key.Kind} {kv.Key.File} ({kv.Value}, listed {listed.GetValueOrDefault(kv.Key)})")
            .Should().BeEmpty(
                "a test waits for the thing itself (a task, a signal) or moves a FakeTimeProvider, " +
                "and a performance check is Benchmark.Within (#5136)");
        listed.Where(kv => found.GetValueOrDefault(kv.Key) < kv.Value)
            .Select(kv => $"{kv.Key.Kind} {kv.Key.File} ({found.GetValueOrDefault(kv.Key)} of {kv.Value})")
            .Should().BeEmpty($"a listed site is gone: lower or remove its entry; {GeneratedTables.HowToRegenerate("wallclock")}");
    }

    [Fact]
    public void TheTotals_OnlyFall()
    {
        // Before the list existed there is nothing to compare with: it starts here.
        Ratchet.Rises("wall-clock-test-sites", tree => Rows(tree.Read(Table) ?? Ratchet.Working.Read(Table))
                .GroupBy(kv => kv.Key.Kind, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value), StringComparer.Ordinal))
            .Should().BeEmpty("a wall-clock wait or timer in a test is removed, never added (#5136)");
    }

    [Theory]
    [InlineData("sleep", "Thread.Sleep(5);")]
    [InlineData("delay", "await Task.Delay(5);")]
    [InlineData("delay", "await Task.WhenAny(game, Task.Delay(\n    TimeSpan.FromSeconds(20)));")]
    [InlineData("stopwatch", "var watch = System.Diagnostics.Stopwatch.StartNew();")]
    [InlineData("stopwatch", "var watch = new Stopwatch();")]
    public void TheScan_SeesEachShape(string kind, string code) =>
        Kinds.Where(k => k.Shape.IsMatch(code)).Select(k => k.Kind).Should().Equal(kind);

    [Theory]
    [InlineData("await Task.Delay(Hang);")]
    [InlineData("await Task.Delay(Timeout, time);")]
    [InlineData("await pending.WaitAsync(TimeSpan.FromMinutes(5));")]
    public void TheScan_LeavesAWaitForTheThingItself(string code) =>
        Kinds.Where(k => k.Shape.IsMatch(code)).Should().BeEmpty();

    private static Dictionary<(string Kind, string File), int> Rows(string? table) =>
        Ratchet.Rows(table).ToDictionary(f => (Kind: f[0], File: f[1]), f => int.Parse(f[2]));

    private static Dictionary<(string Kind, string File), int> Scan()
    {
        var found = new Dictionary<(string Kind, string File), int>();
        var projects = Directory.EnumerateDirectories(Root(), "Majik.*")
            .Select(d => Path.GetFileName(d))
            .Where(d => d.Contains(".Tests", StringComparison.Ordinal) || d == "Majik.TestSupport");
        foreach (var file in projects.SelectMany(p => Ratchet.Working.Files(p)))
        {
            if (!file.EndsWith(".cs", StringComparison.Ordinal) || file == BenchmarkHelper
                || file.EndsWith("/" + nameof(WallClockInTestsGuardTests) + ".cs", StringComparison.Ordinal))
            {
                continue;
            }

            var code = string.Join('\n', Ratchet.Working.Read(file)!.Split('\n')
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            foreach (var (kind, shape) in Kinds)
            {
                var n = shape.Count(code);
                if (n > 0) found[(kind, file)] = n;
            }
        }

        return found;
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test binaries");
    }
}
