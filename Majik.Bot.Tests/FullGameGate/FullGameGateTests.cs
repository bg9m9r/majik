using System.Collections.Concurrent;
using System.Diagnostics;
using FluentAssertions;
using Majik.Bot.Tests.Invariants;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// Full-game gate (issue 3543). Every ordered pair of BotDeckCatalog
/// archetypes × 2 seeds, the heuristic bot on both seats, turn cap 30, run in
/// parallel shards. Per game: the game task does not fault, every card is in
/// exactly one zone at every step boundary (CR 400.1), no contained engine
/// fault is reported, and no event handler throws.
///
/// <para>Known failures are allow-listed by signature, each with a reason and
/// an issue. The gate fails on a signature that is NOT listed (a new bug). A
/// listed signature that no longer occurs is stale, and fails, only when its
/// item is closed; otherwise it warns, because which seeded games reach an open
/// defect moves with bot play. The rule is the same locally and in CI (#5060),
/// but for an item that cannot be read: CI fails, a local run warns;
/// main pushes list such entries on one rolling item (#4199,
/// <see cref="GateAllowListPolicy"/>). It holds for
/// <see cref="NoChangeAllowList"/> too.</para>
///
/// <para>#4465: every game is also checked against the invariants
/// (<see cref="InvariantCatalog"/>), and <see cref="ChaosGames"/> are played
/// with a <see cref="ChaosAgent"/> seat. Both are report-only: violations are
/// listed against <see cref="InvariantAllowList"/> and nothing about them, nor
/// any fault of a chaos game, fails the gate yet.</para>
///
/// <para>#4587: a fixed part of the games is shadowed by the layer engine
/// (<see cref="IsShadowed"/>), because the shadow about doubles a game's time;
/// the invariant soak shadows every game.</para>
/// </summary>
[Trait("Category", "FullGameGate")]
[Collection(HandlerHookCollection.Name)]
[Trait("NotAGuard", "the bot-vs-bot gate plays whole games; CI has its own step for it")]
public class FullGameGateTests
{
    private const int MaxTurns = 30;
    private static readonly int[] Seeds = { 0, 1 };
    private static readonly TimeSpan GameTimeout = HangGuard.Bound;

    private static readonly Lazy<IReadOnlySet<GateGame>> ShadowedBotGames = new(() =>
    {
        // One game for each deck, against the deck half the list further on, the seeds in turn.
        var archetypes = Majik.Bot.Decks.BotDeckCatalog.AllArchetypes.OrderBy(a => a, StringComparer.Ordinal).ToList();
        return archetypes.Select((a, i) =>
            new GateGame(a, archetypes[(i + archetypes.Count / 2) % archetypes.Count], Seeds[i % Seeds.Length])).ToHashSet();
    });

    /// <summary>Whether the gate shadows this game: every chaos game, and one
    /// of <see cref="AllGames"/> for each deck.</summary>
    public static bool IsShadowed(GateGame game) => game.Chaos.Length > 0 || ShadowedBotGames.Value.Contains(game);

    /// <summary>One game as the gate plays it, shadowed or not by <see cref="IsShadowed"/>.</summary>
    internal static Task<GateGameResult> PlayAsync(GateGame game, Func<LayerShadow>? shadow = null) =>
        FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout,
            shadow: IsShadowed(game) ? shadow ?? (static () => new LayerShadow()) : null);

    private sealed record Known(string Reason, int Issue);

    // signature → why it is tolerated + the tracking issue.
    // 3544 = engine crashes / contained faults; 3545 = zone desync; 3543 = this gate.
    private static readonly IReadOnlyDictionary<string, Known> AllowList = new Dictionary<string, Known>
    {
        // The seven "card stays in the Stack zone" entries (Chalice of the
        // Void, Claws of Gix, Mishra's Bauble, Mox Opal, Tormod's Crypt,
        // Walking Ballista, Welding Jar) are gone: every one was a mana value
        // 0 spell countered by EldraziTron's Chalice of the Void at zero,
        // whose counter left the card listed on the stack (issue 3554).
        // The Engineered Explosives entry is gone too: it was listed as
        // intermittent while same-seed games varied (issue 3546); with seeded
        // games it did not occur in repeat runs at 16 and 4 shards.
        // No Timeout or Draw|LoopSafetyNet entry: none occurs. The old
        // Timeout|StateBasedActionExecutedEvent hang (Yawg games) was a Young
        // Wolf / Walking Ballista loop on damage a permanent kept across zones,
        // fixed by clearing marked damage on battlefield entry (CR 704.5g);
        // a future runaway ends as a Draw|LoopSafetyNet signature, which fails
        // the gate as new.
    };

    /// <summary>Parallel shards: one per core, or MAJIK_GATE_SHARDS to try
    /// another runner's core count locally (hosted runners have 4).</summary>
    private static int Shards =>
        int.TryParse(Environment.GetEnvironmentVariable("MAJIK_GATE_SHARDS"), out var n) && n > 0
            ? n : Environment.ProcessorCount;

    private readonly ITestOutputHelper _out;
    public FullGameGateTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task YawgmothMirrorSpymastersVaultResolvesWithAnEffect()
    {
        var result = await PlayAsync(new GateGame("Yawg", "Yawg", 1));
        result.NoChange.Should().NotContainKey("NoChange|Activation|Spymaster's Vault");
    }

    public static IReadOnlyList<GateGame> AllGames()
    {
        var archetypes = Majik.Bot.Decks.BotDeckCatalog.AllArchetypes.OrderBy(a => a, StringComparer.Ordinal).ToList();
        return (from a in archetypes from b in archetypes from s in Seeds select new GateGame(a, b, s)).ToList();
    }

    /// <summary>Each archetype once as the chaos seat on each side, against the
    /// next one: 50 games, seeded like every other.</summary>
    public static IReadOnlyList<GateGame> ChaosGames()
    {
        var archetypes = Majik.Bot.Decks.BotDeckCatalog.AllArchetypes.OrderBy(a => a, StringComparer.Ordinal).ToList();
        return archetypes.SelectMany((a, i) => new[]
        {
            new GateGame(a, archetypes[(i + 1) % archetypes.Count], 0, "A"),
            new GateGame(archetypes[(i + 1) % archetypes.Count], a, 1, "B"),
        }).ToList();
    }

    private async Task<(IReadOnlyList<GateGameResult> Results, TimeSpan Wall)> RunChaosGamesAsync()
    {
        var results = new ConcurrentBag<GateGameResult>();
        var wall = Stopwatch.StartNew();
        using (FullGameGateRunner.CaptureHandlerFaults())
        {
            await Parallel.ForEachAsync(ChaosGames(),
                new ParallelOptions { MaxDegreeOfParallelism = Shards },
                async (game, _) => results.Add(await PlayAsync(game)));
        }
        return (results.ToList(), wall.Elapsed);
    }

    /// <summary>#4587 — what the shadow cost: its time in each shadowed game.</summary>
    private void ReportShadow(IReadOnlyCollection<GateGameResult> all)
    {
        var results = all.Where(r => r.Shadow is not null).ToList();
        var spent = results.Select(r => r.Shadow!.Spent.TotalMilliseconds).Order().ToList();
        _out.WriteLine($"GATE layer shadow games={results.Count} of {all.Count} comparisons={results.Sum(r => r.Shadow!.Comparisons)} " +
                       $"per game p50={spent[spent.Count / 2]:F0}ms mean={spent.Average():F0}ms max={spent[^1]:F0}ms " +
                       $"({spent.Sum() / results.Sum(r => r.Elapsed.TotalMilliseconds):P0} of game time)");
    }

    /// <summary>#4465 — report-only: never fails the gate.</summary>
    private void ReportInvariants(IReadOnlyCollection<GateGameResult> botGames,
        IReadOnlyList<GateGameResult> chaosGames, TimeSpan chaosWall)
    {
        _out.WriteLine($"GATE chaos games={chaosGames.Count} wall={chaosWall.TotalSeconds:F1}s " +
                       $"finished={chaosGames.Count(r => r.Winner != "none")}");
        foreach (var g in chaosGames.SelectMany(r => r.Signatures.Select(s => (r.Game, s.Key, s.Value)))
                     .GroupBy(x => x.Key).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var eg = g.OrderBy(x => x.Game.ToString(), StringComparer.Ordinal).First();
            _out.WriteLine($"GATE chaos sig (report-only) {g.Count()}x {g.Key}  e.g. {eg.Game} ({eg.Value})");
        }
        var all = botGames.Concat(chaosGames).ToList();
        foreach (var line in InvariantReport.Lines(all, "GATE ")) _out.WriteLine(line);
        var notes = InvariantReport.AllowListNotes(all);
        _out.WriteLine($"GATE invariant allow-list entries={InvariantAllowList.Gate.Count} notes={notes.Count} (report-only)");
        InvariantReport.Publish(notes,
            Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY"),
            Environment.GetEnvironmentVariable(GateAllowListPolicy.WarningsFileVariable));
    }

    [Fact]
    [ExpectsContainedFault] // the gate accounts for contained faults itself, against the allow-list
    public async Task EveryArchetypePairing_PlaysToCompletion_WithoutNewFaultsOrZoneDesyncs()
    {
        var games = AllGames();
        var results = new ConcurrentBag<GateGameResult>();
        var wall = Stopwatch.StartNew();
        using (FullGameGateRunner.CaptureHandlerFaults())
        {
            await Parallel.ForEachAsync(games,
                new ParallelOptions { MaxDegreeOfParallelism = Shards },
                async (game, _) => results.Add(await PlayAsync(game)));
        }
        wall.Stop();

        var times = results.Select(r => r.Elapsed.TotalMilliseconds).OrderBy(t => t).ToList();
        double P(double q) => times[Math.Min(times.Count - 1, (int)(q * times.Count))];
        _out.WriteLine($"GATE games={games.Count} shards={Shards} wall={wall.Elapsed.TotalSeconds:F1}s " +
                       $"p50={P(0.50):F1}ms p95={P(0.95):F1}ms p99={P(0.99):F1}ms max={times[^1]:F0}ms");
        var slowest = results.OrderByDescending(r => r.Elapsed).First();
        _out.WriteLine($"GATE slowest: {slowest.Game} {slowest.Elapsed.TotalMilliseconds:F0}ms turns={slowest.Turns}");
        // Games that ran to the turn cap: a rise means the bots
        // stall more (holding a spell with nothing to aim it at, for example).
        _out.WriteLine($"GATE turn-cap games={results.Count(r => r.Turns >= MaxTurns)} of {results.Count} (cap {MaxTurns} turns)");

        // MAJIK_GATE_RESULTS=<path>: one line per game (game, winner, turns),
        // sorted, so two runs (a branch and main) can be compared game by game
        // when a change alters bot play.
        if (Environment.GetEnvironmentVariable("MAJIK_GATE_RESULTS") is { Length: > 0 } resultsPath)
            File.WriteAllLines(resultsPath, results
                .Select(r => $"{r.Game.DeckA}\t{r.Game.DeckB}\t{r.Game.Seed}\t{r.Winner}\t{r.Turns}")
                .OrderBy(l => l, StringComparer.Ordinal));

        var bySignature = results
            .SelectMany(r => r.Signatures.Select(s => (Signature: s.Key, Detail: s.Value, r.Game)))
            .GroupBy(x => x.Signature)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        foreach (var g in bySignature)
        {
            var tag = AllowList.TryGetValue(g.Key, out var k) ? $"known #{k.Issue}" : "NEW";
            var eg = g.OrderBy(x => x.Game.ToString(), StringComparer.Ordinal).First();
            _out.WriteLine($"GATE sig [{tag}] {g.Count()}x {g.Key}  e.g. {eg.Game} ({eg.Detail})");
        }

        var (unlisted, vanishedKeys) = FullGameGateRunner.Evaluate(results,
            AllowList.Keys.ToList());
        foreach (var k in vanishedKeys) _out.WriteLine($"GATE sig [GONE] {k} (#{AllowList[k].Issue})");

        // Casts and activations that changed nothing (NoChangeDetector), per card name.
        var noChange = results.SelectMany(r => r.NoChange.Select(kv => (kv.Key, kv.Value, r.Game)))
            .GroupBy(x => x.Key).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        foreach (var g in noChange)
        {
            var tag = NoChangeAllowList.Entries.TryGetValue(g.Key, out var known) ? "known " + known : "NEW";
            var eg = g.Select(x => x.Game.ToString()).OrderBy(s => s, StringComparer.Ordinal).First();
            _out.WriteLine($"GATE nochange [{tag}] {g.Sum(x => x.Value)}x in {g.Count()} games {g.Key}  e.g. {eg}");
        }
        foreach (var c in NoChangeAllowList.Entries.Values.GroupBy(e => e.Category).OrderBy(c => c.Key))
            _out.WriteLine($"GATE nochange allow-list {c.Key}: {c.Count()}");
        var newNoChange = noChange.Select(g => g.Key).Where(k => !NoChangeAllowList.Entries.ContainsKey(k)).ToList();
        var goneNoChange = NoChangeAllowList.Entries.Keys.Except(noChange.Select(g => g.Key)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (NoChangeAllowListFile.UpdateRequested)
        {
            // MAJIK_UPDATE_NOCHANGE_ALLOWLIST=1: rewrite the list from this run (see NoChangeAllowList).
            NoChangeAllowListFile.Write(noChange.Select(g => g.Key));
            _out.WriteLine($"GATE nochange allow-list rewritten: {newNoChange.Count} added, {goneNoChange.Count} removed ({NoChangeAllowListFile.PathOnDisk})");
            newNoChange.Clear();
            goneNoChange.Clear();
        }
        foreach (var k in goneNoChange) _out.WriteLine($"GATE nochange [GONE] {k}");

        // #4587 — what the shadow of the layer engine cost.
        ReportShadow(results);

        // #4130 — no trigger's resolve body read another ability's targets.
        var crossReads = Majik.Core.Abilities.TriggeredAbility.CrossTargetReads.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        foreach (var x in crossReads) _out.WriteLine($"GATE cross-target read {x}");
        crossReads.Should().BeEmpty("a resolving trigger reads only its own targets (CR 608.2b)");

        // After the checks above, so a chaos game can fail none of them.
        var (chaos, chaosWall) = await RunChaosGamesAsync();
        ReportInvariants(results, chaos, chaosWall);

        // #4199, #5060: NEW fails; GONE warns while its item is open and fails
        // once it is closed, locally and in CI alike (GateAllowListPolicy).
        var allGames = results.Concat(chaos).ToList();
        var gone = vanishedKeys.Select(k => new GoneEntry("signature", k, AllowList[k].Issue))
            .Concat(goneNoChange.Select(k => new GoneEntry("nochange", k, NoChangeAllowList.Entries[k].Issue)))
            // #4587 — a baseline row the gate is named for that no game reaches.
            .Concat(LayerShadowBaseline.Rows
                .Where(r => r.SeenBy == LayerShadowBaseline.Gate
                            && !allGames.Any(g => g.Shadow?.Found.ContainsKey((r.EffectClass, r.Characteristic)) == true))
                .Select(r => new GoneEntry("layer shadow", $"{r.EffectClass}|{r.Characteristic}", int.Parse(r.Issue[1..]))));
        var verdict = GateAllowListPolicy.Judge(
            unlisted.Select(u => $"signature {u}").Concat(newNoChange.Select(n => $"nochange {n}"))
                // #4587 — unlisted differences between the two layer systems in the shadowed games.
                .Concat(FullGameGateRunner.LayerShadowProblems(allGames)),
            gone, GitHubIssueState.Shared.IsOpen, GitHubIssueState.InCi, GitHubIssueState.Shared.ProblemWith);
        _out.WriteLine($"GATE allow-list failures={verdict.Failures.Count} warnings={verdict.Warnings.Count}");
        foreach (var w in verdict.Warnings) _out.WriteLine($"GATE warning {w}");
        GateAllowListPolicy.WriteGone(gone, Environment.GetEnvironmentVariable(GateAllowListPolicy.GoneFileVariable));
        GateAllowListPolicy.Publish(verdict.Warnings,
            Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY"),
            Environment.GetEnvironmentVariable(GateAllowListPolicy.WarningsFileVariable));

        verdict.Failures.Should().BeEmpty(
            "NEW (a signature or no-change card not on its allow-list) is a new engine bug; STALE (a listed one that no " +
            "longer occurs and whose item is closed) is not a new fault: remove the entry (#4199); UNREADABLE (CI could not " +
            "read a listed item from GitHub) is not a new fault either: re-run the job");
    }
}
