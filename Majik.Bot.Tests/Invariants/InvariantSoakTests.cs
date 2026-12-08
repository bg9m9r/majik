using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Majik.Bot.Tests.FullGameGate;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// The invariants over ChaosAgent games across every built-in deck (#4465).
/// Opt-in and report-only: it returns at once unless MAJIK_INVARIANT_SOAK=1.
/// <code>MAJIK_INVARIANT_SOAK=1 dotnet test Majik.Bot.Tests -c Release --filter "Category=InvariantSoak"</code>
/// Optional: MAJIK_INVARIANT_SOAK_GAMES (games per deck, default 16),
/// MAJIK_INVARIANT_SOAK_SUMMARY (summary file, default invariant-soak-summary.txt),
/// MAJIK_GATE_SHARDS.
///
/// <para>One game, with every violation:
/// <c>MAJIK_INVARIANT_GAME="Yawg,Burn,3,A"</c> (deck A, deck B, seed, chaos
/// seats "A", "B", "AB" or empty) and the same filter.</para>
/// </summary>
[Trait("Category", "InvariantSoak")]
[Collection(HandlerHookCollection.Name)]
public class InvariantSoakTests
{
    private const int MaxTurns = 30;
    private static readonly TimeSpan GameTimeout = TimeSpan.FromSeconds(60);
    private readonly ITestOutputHelper _out;
    public InvariantSoakTests(ITestOutputHelper output) => _out = output;

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name);

    /// <summary>Per deck: the opponent cycles through the others, and the chaos
    /// seat through the deck's own, the opponent's and both.</summary>
    public static IReadOnlyList<GateGame> Games(int perDeck)
    {
        var decks = Majik.Bot.Decks.BotDeckCatalog.AllArchetypes.OrderBy(a => a, StringComparer.Ordinal).ToList();
        var games = new List<GateGame>();
        for (var d = 0; d < decks.Count; d++)
            for (var i = 0; i < perDeck; i++)
                games.Add(new GateGame(decks[d], decks[(d + 1 + i % (decks.Count - 1)) % decks.Count], i,
                    (i % 3) switch { 0 => "A", 1 => "B", _ => "AB" }));
        return games;
    }

    [Fact]
    [ExpectsContainedFault]
    public async Task ChaosGames_ReportInvariantViolations()
    {
        if (Env("MAJIK_INVARIANT_SOAK") != "1") return; // opt-in
        var perDeck = int.TryParse(Env("MAJIK_INVARIANT_SOAK_GAMES"), out var p) && p > 0 ? p : 16;
        var shards = int.TryParse(Env("MAJIK_GATE_SHARDS"), out var n) && n > 0 ? n : Environment.ProcessorCount;
        var results = new ConcurrentBag<GateGameResult>();
        var wall = Stopwatch.StartNew();
        using (FullGameGateRunner.CaptureHandlerFaults())
        {
            await Parallel.ForEachAsync(Games(perDeck), new ParallelOptions { MaxDegreeOfParallelism = shards },
                async (game, _) => results.Add(await FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout)));
        }

        var report = new StringBuilder();
        void Line(string s) { report.AppendLine(s); _out.WriteLine(s); }
        Line($"INVARIANT SOAK games={results.Count} shards={shards} wall={wall.Elapsed.TotalSeconds:F0}s " +
             $"finished={results.Count(r => r.Winner != "none")} turns={results.Sum(r => r.Turns)}");
        foreach (var line in InvariantReport.Lines(results)) Line(line);
        foreach (var g in results.SelectMany(r => r.Signatures.Select(s => (r.Game, s.Key, s.Value)))
                     .GroupBy(x => x.Key).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var eg = g.OrderBy(x => x.Game.ToString(), StringComparer.Ordinal).First();
            Line($"chaos signature {g.Count()}x {g.Key} e.g. {eg.Game} ({eg.Value})");
        }
        var path = Env("MAJIK_INVARIANT_SOAK_SUMMARY") is { Length: > 0 } s ? s : "invariant-soak-summary.txt";
        File.WriteAllText(path, report.ToString());
        _out.WriteLine($"INVARIANT SOAK summary written to {Path.GetFullPath(path)}");
    }

    [Fact]
    [ExpectsContainedFault]
    public async Task OneGame_ReportsEveryViolation()
    {
        if (Env("MAJIK_INVARIANT_GAME") is not { Length: > 0 } spec) return; // opt-in
        var parts = spec.Split(',');
        var game = new GateGame(parts[0], parts[1], int.Parse(parts[2]), parts.Length > 3 ? parts[3] : "");
        GateGameResult result;
        using (FullGameGateRunner.CaptureHandlerFaults())
            result = await FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout);
        _out.WriteLine($"{game}: winner {result.Winner}, {result.Turns} turns");
        foreach (var v in result.Violations) _out.WriteLine(v.ToString());
        foreach (var (sig, detail) in result.Signatures) _out.WriteLine($"signature {sig} ({detail})");
    }
}
