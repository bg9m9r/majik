using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Majik.Bot.Tests.Invariants;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// Deck soak (boards #3825 Yawgmoth, #3827 Burn, #4367 Eldrazi Tron): "200 seeded games with the
/// deck on each side finish with no fault, no stall and no action that changes
/// nothing". Opt-in, not part of CI: it returns at once unless
/// <c>MAJIK_DECK_SOAK=1</c>, and has its own category so a filter can select it:
/// <c>MAJIK_DECK_SOAK=1 dotnet test Majik.Bot.Tests -c Release --filter "Category=DeckSoak"</c>.
///
/// <para>Reuses the gate's machinery (<see cref="FullGameGateRunner"/>,
/// <see cref="NoChangeDetector"/>, <see cref="NoChangeAllowList"/>); there is no
/// second classifier. "Each side" = 100 games with the deck as seat 1 (the
/// gate's deck A) and 100 as seat 2 (deck B), each on its own seed (seat 1:
/// 0..99, seat 2: 100..199). The opponent cycles through every other archetype
/// in name order, so each of the 24 others is met 4 or 5 times per side
/// (the Yawg vs Burn pairing included). The deck's mirror is not played.</para>
///
/// <para>Optional: MAJIK_DECK_SOAK_DECKS (comma list, default "Yawg,Burn,EldraziTron"),
/// MAJIK_DECK_SOAK_GAMES (games per seat, default 100), MAJIK_GATE_SHARDS
/// (parallelism), MAJIK_DECK_SOAK_SUMMARY (summary file path; default
/// deck-soak-summary.txt in the test's working directory). The test fails if any
/// deck has a fault, stall or desync anywhere, a no-change signature that is not
/// on <see cref="NoChangeAllowList"/>, or ANY no-change action of the validated
/// deck's own (allow-listed or not; owner decision #4333). An action is the
/// deck's own when its controller is the seat playing it; the opponents'
/// allow-listed no-change actions are listed for information only, as their own
/// board items track them.</para>
///
/// <para>#4465: every soak game is checked against the invariants, and each deck
/// plays further games with a <see cref="ChaosAgent"/> seat
/// (<see cref="ChaosGamesFor"/>, MAJIK_DECK_SOAK_CHAOS games, default 40). The
/// violations and the chaos games' faults are reported in the summary and do not
/// fail the test.</para>
/// </summary>
[Trait("Category", "DeckSoak")]
[Collection(HandlerHookCollection.Name)]
public class DeckSoakTests
{
    private const int MaxTurns = 30;
    private static readonly TimeSpan GameTimeout = HangGuard.Bound;
    private readonly ITestOutputHelper _out;
    public DeckSoakTests(ITestOutputHelper output) => _out = output;

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name);

    private static int Shards =>
        int.TryParse(Env("MAJIK_GATE_SHARDS"), out var n) && n > 0 ? n : Environment.ProcessorCount;

    public static IReadOnlyList<GateGame> GamesFor(string deck, int perSeat)
    {
        var others = Majik.Bot.Decks.BotDeckCatalog.AllArchetypes
            .Where(a => a != deck).OrderBy(a => a, StringComparer.Ordinal).ToList();
        var games = new List<GateGame>();
        for (int i = 0; i < perSeat; i++)
            games.Add(new GateGame(deck, others[i % others.Count], i));
        for (int i = 0; i < perSeat; i++)
            games.Add(new GateGame(others[i % others.Count], deck, perSeat + i));
        return games;
    }

    /// <summary>The deck against each other archetype in turn, the chaos seat
    /// alternating between the deck's own and the opponent's.</summary>
    public static IReadOnlyList<GateGame> ChaosGamesFor(string deck, int count) =>
        GamesFor(deck, (count + 1) / 2)
            .Select((g, i) => g with { Chaos = i % 2 == 0 ? "A" : "B" })
            .ToList();

    private static string Kind(string signature)
    {
        if (signature.StartsWith("Timeout|") || signature.StartsWith("Draw|LoopSafetyNet")) return "stall";
        if (signature.StartsWith("ZoneIntegrity|")) return "desync";
        return "fault";
    }

    [Fact]
    [ExpectsContainedFault]
    public async Task EachDeck_PlaysSoakGames_WithNoFaultStallDesyncOrNoChange()
    {
        if (Env("MAJIK_DECK_SOAK") != "1") return; // opt-in
        var decks = (Env("MAJIK_DECK_SOAK_DECKS") ?? "Yawg,Burn,EldraziTron").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int perSeat = int.TryParse(Env("MAJIK_DECK_SOAK_GAMES"), out var p) && p > 0 ? p : 100;
        var report = new StringBuilder();
        void Line(string s) { report.AppendLine(s); _out.WriteLine(s); }
        var totalFailures = 0;
        var wall = Stopwatch.StartNew();
        Line($"DECK SOAK perSeat={perSeat} shards={Shards} turnCap={MaxTurns} timeout={GameTimeout.TotalSeconds:F0}s");
        var peak = 0L;
        int chaosPerDeck = int.TryParse(Env("MAJIK_DECK_SOAK_CHAOS"), out var c) && c >= 0 ? c : 40;

        foreach (var deck in decks)
        {
            var games = GamesFor(deck, perSeat);
            var results = new ConcurrentBag<GateGameResult>();
            var deckWall = Stopwatch.StartNew();
            using (FullGameGateRunner.CaptureHandlerFaults())
            {
                await Parallel.ForEachAsync(games, new ParallelOptions { MaxDegreeOfParallelism = Shards },
                    async (g, _) =>
                    {
                        results.Add(await FullGameGateRunner.RunAsync(g, MaxTurns, GameTimeout));
                        peak = Math.Max(peak, Process.GetCurrentProcess().WorkingSet64);
                    });
            }
            deckWall.Stop();

            var sigs = results.SelectMany(r => r.Signatures.Select(s => (Sig: s.Key, Detail: s.Value, r.Game)))
                .OrderBy(x => x.Game.ToString(), StringComparer.Ordinal).ToList();
            int Count(string kind) => results.Count(r => r.Signatures.Keys.Any(k => Kind(k) == kind));
            var noChange = results.SelectMany(r => r.NoChange.Select(kv => (Sig: kv.Key, N: kv.Value, r.Game)))
                .OrderBy(x => x.Game.ToString(), StringComparer.Ordinal).ToList();
            var noChangeGames = results.Count(r => r.NoChange.Count > 0);
            // #4333 — the deck's own actions: those its seat controlled.
            var own = results.SelectMany(r =>
                {
                    var seat = r.Game.DeckA == deck ? "A" : "B";
                    return r.NoChangeBySeat.Where(kv => kv.Key.StartsWith(seat + "|", StringComparison.Ordinal))
                        .Select(kv => (Sig: kv.Key[2..], N: kv.Value, r.Game));
                })
                .OrderBy(x => x.Game.ToString(), StringComparer.Ordinal).ToList();
            var ownActions = own.Sum(x => x.N);
            var finished = results.Count(r => r.Winner != "none");
            var capped = results.Count(r => r.Turns >= MaxTurns);
            var wins = results.Count(r => (r.Game.DeckA == deck && r.Winner == "A") || (r.Game.DeckB == deck && r.Winner == "B"));
            var newNoChange = noChange.Select(x => x.Sig).Distinct().Count(k => !NoChangeAllowList.Entries.ContainsKey(k));
            var fails = Count("fault") + Count("stall") + Count("desync") + newNoChange + own.Select(x => x.Sig).Distinct().Count();
            totalFailures += fails;

            Line("");
            Line($"== {deck}: games={results.Count} finished={finished} (won={wins}, turn-cap={capped}) " +
                 $"faults={Count("fault")} stalls={Count("stall")} no-change-games={noChangeGames} " +
                 $"no-change-actions={noChange.Sum(x => x.N)} (opponents'={noChange.Sum(x => x.N) - ownActions}, new-signatures={newNoChange}) OWN-DECK-no-change={ownActions} desyncs={Count("desync")} " +
                 $"wall={deckWall.Elapsed.TotalSeconds:F0}s");
            foreach (var (sig, detail, game) in sigs)
                Line($"  [{Kind(sig)}] {game} :: {sig} :: {detail}");
            foreach (var g in own.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal))
                Line($"  [OWN-DECK no-change] {g.Sum(x => x.N)}x in {g.Select(x => x.Game).Distinct().Count()} games {g.Key}; " +
                     $"all: {string.Join("; ", g.Select(x => $"{x.Game} x{x.N}"))}");
            foreach (var g in noChange.GroupBy(x => x.Sig).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var tag = NoChangeAllowList.Entries.TryGetValue(g.Key, out var k) ? $"on allow-list #{k.Issue}" : "NOT on allow-list";
                Line($"  [no-change, any seat] {g.Sum(x => x.N)}x in {g.Select(x => x.Game).Distinct().Count()} games {g.Key} ({tag}); " +
                     $"first: {g.First().Game}; all: {string.Join("; ", g.Select(x => $"{x.Game} x{x.N}"))}");
            }

            // #4465 — report-only: the invariants, with chaos games added.
            var chaos = new ConcurrentBag<GateGameResult>();
            using (FullGameGateRunner.CaptureHandlerFaults())
            {
                await Parallel.ForEachAsync(ChaosGamesFor(deck, chaosPerDeck), new ParallelOptions { MaxDegreeOfParallelism = Shards },
                    async (g, _) => chaos.Add(await FullGameGateRunner.RunAsync(g, MaxTurns, GameTimeout)));
            }
            foreach (var x in chaos.SelectMany(r => r.Signatures.Select(s => (r.Game, s.Key, s.Value)))
                         .OrderBy(x => x.Game.ToString(), StringComparer.Ordinal))
                Line($"  [chaos, report-only] {x.Game} :: {x.Key} :: {x.Value}");
            foreach (var line in InvariantReport.Lines(results.Concat(chaos).ToList(), "  "))
                Line(line);
        }
        wall.Stop();
        Line("");
        Line($"DECK SOAK total wall={wall.Elapsed.TotalSeconds:F0}s peakWorkingSet={peak / (1024 * 1024)}MB");

        var path = Env("MAJIK_DECK_SOAK_SUMMARY") is { Length: > 0 } s ? s : "deck-soak-summary.txt";
        File.WriteAllText(path, report.ToString());
        _out.WriteLine($"DECK SOAK summary written to {Path.GetFullPath(path)}");
        Assert.True(totalFailures == 0, $"{totalFailures} deck-soak failure(s); see {Path.GetFullPath(path)}");
    }
}
