using System.Diagnostics;
using System.Text;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #4584 — time per <see cref="LayerEngine.Compute"/> on the boards of the
/// full-game gate. Opt-in, not part of CI: it returns at once unless
/// <c>MAJIK_LAYER_TIMING=1</c>:
/// <c>MAJIK_LAYER_TIMING=1 dotnet test Majik.Bot.Tests -c Release --filter "Category=LayerTiming"</c>.
///
/// <para>It plays gate games (every n-th of <see cref="FullGameGateTests.AllGames"/>,
/// MAJIK_LAYER_TIMING_GAMES of them, default 50; one at a time, so the times are
/// not those of a loaded machine) and, at the start of every step, reads the
/// game through the legacy adapter, computes the view, and compares it with the
/// legacy layer system's answers. It reports the time to read the board, the
/// time to compute it, how the time grows with the board and with the opaque
/// legacy parts, and the differences by characteristic. Nothing is asserted but
/// that no board failed to compute: the differences are judged by the shadow
/// mode of structural step 6.5 (#4587).</para>
///
/// <para>#4587: <see cref="Shadow_OverheadPerGame_AndTheSameGames"/> plays every
/// gate game, chaos games included, once without and once with the shadow, and
/// reports what it adds to a game. It asserts the games are the same.</para>
///
/// <para>#4586: it also reports what finding the order of the effects cost on each
/// board (CR 613.8): the pairs of parts the engine asked about, the trial
/// applications it needed, and the dependencies and loops it found.
/// <see cref="LayerDependencyCeilingTests"/> holds the ceiling in CI.</para>
///
/// <para>MAJIK_LAYER_TIMING_SUMMARY names the summary file (default
/// layer-timing-summary.txt in the test's working directory).</para>
/// </summary>
[Trait("Category", "LayerTiming")]
[Collection(HandlerHookCollection.Name)]
public sealed class LayerEngineTimingTests
{
    private const int MaxTurns = 30;
    private static readonly TimeSpan GameTimeout = TimeSpan.FromSeconds(120);
    private readonly ITestOutputHelper _out;
    public LayerEngineTimingTests(ITestOutputHelper output) => _out = output;

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name);

    private sealed record Board(
        int Objects, int Battlefield, int Created, int Statics, int Opaque, double CaptureMicros, double ComputeMicros, double LegacyMicros,
        LayerEngine.Work Work);

    [Fact]
    [ExpectsContainedFault]
    public async Task Compute_OnTheGatesBoards_IsTimedAndComparedWithTheLegacyAnswers()
    {
        if (Env("MAJIK_LAYER_TIMING") != "1") return; // opt-in
        var wanted = int.TryParse(Env("MAJIK_LAYER_TIMING_GAMES"), out var n) && n > 0 ? n : 50;
        var all = FullGameGateTests.AllGames();
        var stride = Math.Max(1, all.Count / wanted);
        var games = all.Where((_, i) => i % stride == 0).Take(wanted).ToList();

        var boards = new List<Board>();
        var differences = new Dictionary<string, int>(StringComparer.Ordinal);
        var differenceExamples = new Dictionary<string, int>(StringComparer.Ordinal);
        var opaqueClasses = new Dictionary<string, int>(StringComparer.Ordinal);
        var failures = new Dictionary<string, int>(StringComparer.Ordinal);
        var boardsThatDiffer = 0;

        void Probe(Majik.Core.Game.Game game)
        {
            try
            {
                var start = Stopwatch.GetTimestamp();
                // A watcher: its reads leave the game's caches as they were.
                var capture = game.Services.Effects.Observe(() => LegacyBoard.Capture(game));
                var captured = Stopwatch.GetTimestamp();
                LayerEngine.Work work = default!;
                var view = game.Services.Effects.Observe(() => LayerEngine.Compute(capture.Board, capture.Effects, out work));
                var computed = Stopwatch.GetTimestamp();
                var battlefield = 0;
                foreach (var player in game.Players)
                    foreach (var card in player.Zones.GetZone(ZoneType.Battlefield).CardsView)
                        if (card is Permanent permanent) { battlefield++; game.Services.Effects.Compute(permanent); }
                var legacy = Stopwatch.GetTimestamp();

                var statics = 0;
                foreach (var obj in capture.Board.Objects)
                    foreach (var ability in obj.Printed.Abilities)
                    {
                        if (ability.Def is not AbilityDef.Static of) continue;
                        statics++;
                        foreach (var part in of.Effect.Parts)
                            if (part is LayerPart.Opaque opaque) Count(opaqueClasses, opaque.EffectClass);
                    }
                foreach (var effect in capture.Effects)
                    foreach (var part in effect.Def.Parts)
                        if (part is LayerPart.Opaque opaque) Count(opaqueClasses, opaque.EffectClass);

                boards.Add(new Board(
                    capture.Board.Objects.Length, battlefield, capture.Effects.Count, statics, capture.OpaqueParts,
                    Micros(start, captured), Micros(captured, computed), Micros(computed, legacy), work));

                var found = LayerShadow.Compare(game, view);
                if (found.Count > 0) boardsThatDiffer++;
                foreach (var difference in found)
                {
                    Count(differences, difference.Characteristic);
                    Count(differenceExamples, $"{difference.Characteristic} | {difference.Object} | view {difference.View} | legacy {difference.Legacy}");
                }
            }
            catch (Exception ex)
            {
                // An event handler must not throw (the facade's fail-fast sink): record it.
                Count(failures, $"{ex.GetType().Name}: {ex.Message} @ {FullGameGateRunner.TopEngineFrame(ex)}");
            }
        }

        var wall = Stopwatch.StartNew();
        var results = new List<GateGameResult>();
        using (FullGameGateRunner.CaptureHandlerFaults())
        {
            foreach (var game in games)
            {
                results.Add(await FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout,
                    facade => facade.EventBus.Subscribe<StepStartedEvent>(_ => Probe(facade.Alice.Game!))));
            }
        }
        wall.Stop();

        var report = new StringBuilder();
        void Line(string s) { report.AppendLine(s); _out.WriteLine(s); }
        Line($"LAYER TIMING games={games.Count} boards={boards.Count} wall={wall.Elapsed.TotalSeconds:F0}s turns={results.Sum(r => r.Turns)}");
        Line("times in microseconds: median / mean / p95 / max");
        Line($"  read the game (LegacyBoard.Capture):   {Stats(boards.Select(b => b.CaptureMicros))}");
        Line($"  LayerEngine.Compute:                   {Stats(boards.Select(b => b.ComputeMicros))}");
        Line($"  legacy, every battlefield permanent:   {Stats(boards.Select(b => b.LegacyMicros))}   (its cache as the game left it)");
        Line($"board: objects median {Median(boards.Select(b => (double)b.Objects)):F0}, battlefield median {Median(boards.Select(b => (double)b.Battlefield)):F0} max {boards.Select(b => b.Battlefield).DefaultIfEmpty().Max()}; "
             + $"effects median {Median(boards.Select(b => (double)(b.Created + b.Statics))):F0} max {boards.Select(b => b.Created + b.Statics).DefaultIfEmpty().Max()}");
        Line("Compute by opaque legacy parts on the board:");
        foreach (var bucket in boards.GroupBy(b => b.Opaque switch { 0 => "0", <= 2 => "1-2", <= 5 => "3-5", <= 10 => "6-10", <= 20 => "11-20", _ => "21+" })
                     .OrderBy(g => g.Min(b => b.Opaque)))
            Line($"  {bucket.Key,5} parts: {bucket.Count(),6} boards  {Stats(bucket.Select(b => b.ComputeMicros))}");
        Line("Compute by permanents on the battlefield:");
        foreach (var bucket in boards.GroupBy(b => b.Battlefield switch { <= 5 => "0-5", <= 10 => "6-10", <= 20 => "11-20", <= 30 => "21-30", _ => "31+" })
                     .OrderBy(g => g.Min(b => b.Battlefield)))
            Line($"  {bucket.Key,5} permanents: {bucket.Count(),6} boards  {Stats(bucket.Select(b => b.ComputeMicros))}");
        Line("finding the order (CR 613.8), per Compute: median / mean / p95 / max, and the sum over all boards");
        Line($"  pairs of parts asked about:            {Counts(boards.Select(b => b.Work.Pairs))}");
        Line($"  trial applications:                    {Counts(boards.Select(b => b.Work.TrialApplications))}");
        Line($"  dependencies found:                    {Counts(boards.Select(b => b.Work.Dependencies))}");
        Line($"  parts taken from a loop (613.8b):      {Counts(boards.Select(b => b.Work.Loops))}");
        Line($"  boards with a trial application: {boards.Count(b => b.Work.TrialApplications > 0)}, with a dependency: {boards.Count(b => b.Work.Dependencies > 0)}, with a loop: {boards.Count(b => b.Work.Loops > 0)}");
        Line($"opaque legacy parts by class ({opaqueClasses.Count} classes seen):");
        foreach (var (name, count) in opaqueClasses.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).Take(25))
            Line($"  {count,7}  {name}");
        Line($"boards where the view and the legacy system differ: {boardsThatDiffer} of {boards.Count}");
        foreach (var (characteristic, count) in differences.OrderByDescending(c => c.Value))
            Line($"  {count,7}  {characteristic}");
        Line("most frequent differences:");
        foreach (var (example, count) in differenceExamples.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).Take(40))
            Line($"  {count,7}  {example}");
        Line($"boards that failed to compute: {failures.Values.Sum()}");
        foreach (var (failure, count) in failures.OrderByDescending(c => c.Value).Take(20))
            Line($"  {count,7}  {failure}");

        await File.WriteAllTextAsync(Env("MAJIK_LAYER_TIMING_SUMMARY") ?? "layer-timing-summary.txt", report.ToString());
        Assert.True(boards.Count > 0, "no board was computed");
        Assert.True(failures.Count == 0, "boards failed to compute:\n" + string.Join("\n", failures.Keys.Take(10)));
    }

    [Fact]
    [ExpectsContainedFault]
    public async Task Shadow_OverheadPerGame_AndTheSameGames()
    {
        if (Env("MAJIK_LAYER_TIMING") != "1") return; // opt-in
        var games = FullGameGateTests.AllGames().Concat(FullGameGateTests.ChaosGames()).ToList();
        var changed = new List<string>();
        var runs = new List<(GateGameResult Without, GateGameResult With)>();
        using (FullGameGateRunner.CaptureHandlerFaults())
        {
            foreach (var game in games)
            {
                var without = await FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout);
                var with = await FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout, shadow: static () => new Majik.TestSupport.LayerShadow());
                runs.Add((without, with));
                if ((without.Winner, without.Turns, without.Events) != (with.Winner, with.Turns, with.Events))
                    changed.Add($"{game}: {without.Winner}/{without.Turns}/{without.Events} without, {with.Winner}/{with.Turns}/{with.Events} with");
            }
        }

        var report = new StringBuilder();
        void Line(string s) { report.AppendLine(s); _out.WriteLine(s); }
        Line($"LAYER SHADOW games={runs.Count} changed={changed.Count} comparisons per game median {Median(runs.Select(r => (double)r.With.Shadow!.Comparisons)):F0}");
        Line("per game, milliseconds: median / mean / p95 / max");
        Line($"  game without the shadow: {Stats(runs.Select(r => r.Without.Elapsed.TotalMilliseconds))}");
        Line($"  game with the shadow:    {Stats(runs.Select(r => r.With.Elapsed.TotalMilliseconds))}");
        Line($"  in the shadow:           {Stats(runs.Select(r => r.With.Shadow!.Spent.TotalMilliseconds))}");
        foreach (var line in changed.Concat(FullGameGateRunner.LayerShadowProblems(runs.Select(r => r.With)))) Line(line);
        await File.WriteAllTextAsync(Env("MAJIK_LAYER_SHADOW_SUMMARY") ?? "layer-shadow-summary.txt", report.ToString());
        Assert.True(changed.Count == 0, "the shadow changed games: " + string.Join("; ", changed.Take(10)));
    }

    private static void Count(Dictionary<string, int> counts, string key) =>
        counts[key] = counts.GetValueOrDefault(key) + 1;

    private static double Micros(long from, long to) => (to - from) * 1_000_000.0 / Stopwatch.Frequency;

    private static double Median(IEnumerable<double> values) => Percentile(values.Order().ToList(), 0.5);

    private static double Percentile(List<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(p * sorted.Count))];

    private static string Counts(IEnumerable<int> values)
    {
        var sorted = values.Select(v => (double)v).Order().ToList();
        if (sorted.Count == 0) return "none";
        return $"{Percentile(sorted, 0.5),8:F0} / {sorted.Average(),8:F2} / {Percentile(sorted, 0.95),8:F0} / {sorted[^1],9:F0}   sum {sorted.Sum():F0}";
    }

    private static string Stats(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0) return "none";
        return $"{Percentile(sorted, 0.5),8:F0} / {sorted.Average(),8:F0} / {Percentile(sorted, 0.95),8:F0} / {sorted[^1],9:F0}";
    }
}
