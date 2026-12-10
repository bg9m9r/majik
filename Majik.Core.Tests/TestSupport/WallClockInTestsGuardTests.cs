using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TestSupportGuards;

/// <summary>
/// #5136 — a test that sleeps, waits a fixed time or times itself passes or
/// fails with the load of the machine it runs on. No test project gains such a
/// site: the ones there were are listed in <c>wall-clock-test-sites.tsv</c>,
/// which only shrinks. <see cref="WallClockScan"/> says what a site is.
/// </summary>
[Trait("Category", "Guard")]
public sealed class WallClockInTestsGuardTests
{
    private const string Table = "Majik.Core.Tests/TestSupport/wall-clock-test-sites.tsv";
    private const string Switch = "MAJIK_UPDATE_WALL_CLOCK_SITES";

    private const string TestSupport = "Majik.TestSupport";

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
    [InlineData("sleep", "Thread.Sleep(Short);")]
    [InlineData("delay", "await Task.Delay(5);")]
    [InlineData("delay", "await Task.WhenAny(pending, Task.Delay(\n    TimeSpan.FromSeconds(20)));")]
    [InlineData("delay", "await Task.Delay(TimeSpan.FromMinutes(5));")]
    [InlineData("delay", "await Task.Delay(Short);")]
    [InlineData("delay", "await Task.Delay(Brief, ct);")]
    [InlineData("delay", "const int Wait = 50; await Task.Delay(Wait);")]
    [InlineData("delay", "await Task.Delay(length);")]
    [InlineData("delay", "await Task.Delay(TimeSpan.FromMilliseconds(length));")]
    [InlineData("delay", "var pause = TimeSpan.FromMinutes(5); await Task.Delay(pause);")]
    [InlineData("delay", "await System.Threading.Tasks.Task.Delay(Hang / 100);")]
    [InlineData("delay", "await Task.Delay(Brief, TimeProvider.System, ct);")]
    [InlineData("wait", "pending.Wait(5000);")]
    [InlineData("wait", "pending.Wait(TimeSpan.FromSeconds(5));")]
    [InlineData("wait", "await pending.WaitAsync(Brief);")]
    [InlineData("wait", "engine.Result.WaitAsync(new TimeSpan(0, 0, 2), ct);")]
    [InlineData("wait", "SpinWait.SpinUntil(() => pending.IsCompleted, Short);")]
    [InlineData("wait", "var pause = TimeSpan.FromSeconds(5); await pending.WaitAsync(pause);")]
    [InlineData("wait", "await pending.WaitAsync(Brief, TimeProvider.System);")]
    [InlineData("deadline", "while (DateTime.UtcNow < deadline) { }")]
    [InlineData("deadline", "while (!pending.IsCompleted && DateTime.Now <= deadline) { }")]
    [InlineData("deadline", "var end = Environment.TickCount64 + 100; while (Environment.TickCount64 < end) { }")]
    [InlineData("deadline", "var end = Environment.TickCount + 100; do { } while (end > Environment.TickCount);")]
    [InlineData("deadline", "while (watch.Elapsed < Brief) { }")]
    [InlineData("deadline", "while (true) { var now = DateTimeOffset.UtcNow; if (now > deadline) break; }")]
    [InlineData("deadline", "var start = DateTime.UtcNow; for (;;) { if (DateTime.UtcNow - start > Brief) throw new Exception(); }")]
    [InlineData("deadline", "while (TimeProvider.System.GetUtcNow() < deadline) { }")]
    [InlineData("stopwatch", "var run = System.Diagnostics.Stopwatch.StartNew();")]
    [InlineData("stopwatch", "var run = new Stopwatch();")]
    [InlineData("stopwatch", "Stopwatch run = new();")]
    [InlineData("stopwatch", "var from = Stopwatch.GetTimestamp();")]
    public void TheScan_SeesEachShape(string kind, string code) => KindsIn(code).Should().Equal(kind);

    [Theory]
    [InlineData("await Task.Delay(Hang);")]
    [InlineData("await Task.Delay(Long, ct);")]
    [InlineData("await Task.Delay(Timeout.Infinite, ct);")]
    [InlineData("await Task.Delay(Timeout.InfiniteTimeSpan, ct);")]
    [InlineData("await Task.Delay(Brief, time);")]
    [InlineData("await Task.Delay(Brief, new FakeTimeProvider(), ct);")]
    [InlineData("await pending.WaitAsync(TimeSpan.FromMinutes(5));")]
    [InlineData("await pending.WaitAsync(Hang, ct); pending.Wait(ct); pending.Wait(0);")]
    [InlineData("var stamp = DateTime.UtcNow; for (var i = 0; i < length; i++) { var at = DateTime.UtcNow; }")]
    [InlineData("while (time.GetUtcNow() < deadline) { }")]
    [InlineData("await pending.WaitAsync(Brief, time);")]
    [InlineData("var made = new System.Text.StringBuilder(DateTime.UtcNow.ToString()); for (var i = 0; i < made.Length; i++) { }")]
    [InlineData("// Thread.Sleep(5) and Task.Delay(5)\nvar text = \"Task.Delay(5)\";")]
    public void TheScan_LeavesAWaitForTheThingItself(string code) => KindsIn(code).Should().BeEmpty();

    private static IEnumerable<string> KindsIn(string body) =>
        WallClockScan.Scan([("Snippet.cs", $$"""
            using System.Diagnostics;
            class Snippet
            {
                const int Short = 50;
                const int Long = 60_000;
                static readonly TimeSpan Brief = TimeSpan.FromSeconds(5);
                static readonly TimeSpan Hang = TimeSpan.FromMinutes(5);
                async Task Run(int length, TimeProvider time, CancellationToken ct, Task pending, Stopwatch watch, DateTimeOffset deadline)
                {
                    {{body}}
                }
            }
            """)]).Keys.Select(k => k.Kind);

    private static Dictionary<(string Kind, string File), int> Rows(string? table) =>
        Ratchet.Rows(table).ToDictionary(f => (Kind: f[0], File: f[1]), f => int.Parse(f[2]));

    private static Dictionary<(string Kind, string File), int> Scan()
    {
        var projects = Directory.EnumerateDirectories(Root(), "Majik.*")
            .Select(d => Path.GetFileName(d))
            .Where(d => d.Contains(".Tests", StringComparison.Ordinal) || d == TestSupport)
            .ToList();
        var sources = projects.ToDictionary(p => p, p => Ratchet.Working.Files(p)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal))
            .Select(f => (Path: f, Code: Ratchet.Working.Read(f)!))
            .ToList());

        // One compilation per project, as the build has: the harness's names are in every one.
        return projects
            .SelectMany(p => WallClockScan.Scan(
                sources[p].Where(f => f.Path != BenchmarkHelper).ToList(),
                p == TestSupport ? null : sources[TestSupport]))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test binaries");
    }
}
