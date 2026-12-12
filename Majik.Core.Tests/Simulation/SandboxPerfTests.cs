using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Majik.Core.Counters;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;
using Majik.TestSupport;

namespace Majik.Core.Tests.Simulation;

[CollectionDefinition(nameof(SandboxMeasurements), DisableParallelization = true)]
public sealed class SandboxMeasurements;

/// <summary>
/// Phase-0 performance gate: measures clone cost (µs) and rollout cost (ms)
/// for a representative mid-game board, then reports implied rollouts/3-second
/// decision window. The printed [PERF] line is the real deliverable; the
/// timing is report-only; allocation per clone is the guard.
///
/// Board: each player has 5 creatures (mix of tapped/untapped, with
/// damage/counters), 5 lands, 3 hand cards, and a 20-card basic-land library
/// so the draw step doesn't immediately deck them out.
/// </summary>
[Collection(nameof(SandboxMeasurements))]
public sealed class SandboxPerfTests
{
    private readonly TestGame _game = new();
    private readonly ITestOutputHelper _out;
    public SandboxPerfTests(ITestOutputHelper o) => _out = o;

    [Fact]
    [Trait("Category", "Measurement")]
    public async Task SeededForks_ReportProcessCpuAndAllocations()
    {
        if (Environment.GetEnvironmentVariable("MAJIK_FORK_MEASURE") != "1") return;
        using var process = Process.GetCurrentProcess();
        foreach (var (seats, entries) in new[] { (2, 0), (3, 0), (3, 1), (3, 5), (3, 32) })
        foreach (int seed in new[] { 103, 271 })
        {
            using var ids = DeterministicIdScope.Push(new DeterministicIdSource(seed));
            var deck = Enumerable.Repeat("Forest", 20).ToArray();
            using var game = new TestGame(alice: new(Deck: deck), bob: new(Deck: deck),
                carol: seats == 3 ? new(Deck: deck) : null, seed: seed);
            for (int i = 0; i < entries; i++)
            {
                var shock = game.Place(game.Alice, "Shock", ZoneType.Hand);
                game.AddMana(game.Alice, "R");
                (await game.CastAsync(game.Alice, shock, game.Bob)).Should().BeTrue();
            }
            game.Services.Stack.Count.Should().Be(entries);

            SandboxGame Fork() => SandboxGame.From(game.Players, new GameRandom(seed), _ => new DeterministicBotAgent(),
                game.Services.Stack, game.Services.TurnState, game.Services.Cards);

            for (int depth = 1; depth <= 2; depth++)
            {
                SandboxGame Construct()
                {
                    var copy = Fork();
                    return depth == 1 ? copy : SandboxGame.From(copy.Game.Players, new GameRandom(seed),
                        _ => new DeterministicBotAgent(), copy.State.Stack, copy.Game.Services.TurnState, copy.Game.Services.Cards);
                }

                for (int i = 0; i < 20; i++) _ = Construct();
                var sample = Construct();
                var boundary = Digest(sample, sample.State.Stack);
                const int forks = 150;
                var allocations = GC.GetTotalAllocatedBytes(precise: true);
                var cpu = process.TotalProcessorTime;
                for (int i = 0; i < forks; i++) _ = Construct();
                Report("construction", depth, forks * depth, allocations, cpu, boundary);
            }

            // Play only the matched empty-stack workloads. Report occupied positions separately.
            if (entries != 0) continue;
            for (int i = 0; i < 4; i++) await Play(Fork());
            const int games = 40;
            var beforeBytes = GC.GetTotalAllocatedBytes(precise: true);
            var beforeCpu = process.TotalProcessorTime;
            SandboxGame? final = null;
            for (int i = 0; i < games; i++)
            {
                final = Fork();
                await Play(final);
            }
            Report("six-turn-game", 1, games, beforeBytes, beforeCpu, fingerprint: null);
            _out.WriteLine($"[FORK-GAME] seats={seats} seed={seed} fingerprint={Digest(final!, final!.Game.Services.Stack)}");

            void Report(string workload, int depth, int count, long before, TimeSpan start, string? fingerprint)
            {
                double cpuMs = (process.TotalProcessorTime - start).TotalMilliseconds / count;
                long bytes = (GC.GetTotalAllocatedBytes(precise: true) - before) / count;
                _out.WriteLine(FormattableString.Invariant(
                    $"[FORK-PERF] {workload} seats={seats} entries={entries} seed={seed} depth={depth} n={count} cpuMs={cpuMs:F4} bytes={bytes} fingerprint={fingerprint}"));
            }
        }

        static async Task Play(SandboxGame sandbox) =>
            await sandbox.Driver.RunGameAsync(maxTurns: 6, startingPlayerIndex: 0);

        static string Digest(SandboxGame sandbox, Majik.Core.Stack.Stack? stack) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(StateFingerprint.Of(
                sandbox.Game.Players, stack, sandbox.Game.Services.Triggers.PendingCount, includeStackIdentity: true))))[..16];
    }

    [Fact]
    public void Bench_CloneAndRollout_ReportsCost()
    {
        var (alice, bob) = BuildRepresentativeMidGameBoard();
        var players = new[] { alice, bob };

        // ── Clone benchmark ─────────────────────────────────────────────────
        // Warm up the JIT before timing.
        for (var i = 0; i < 20; i++) _ = GameStateCloner.Clone(players);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        const int N = 500;
        for (var i = 0; i < N; i++) _ = GameStateCloner.Clone(players);
        sw.Stop();
        var perCloneUs = sw.Elapsed.TotalMilliseconds * 1000.0 / N;

        // ── Rollout benchmark ───────────────────────────────────────────────
        // Warm up one full rollout first (JIT + first-run allocation).
        RunOneRollout(players, seed: 999);

        sw.Restart();
        const int R = 30;
        for (var i = 0; i < R; i++) RunOneRollout(players, seed: i);
        sw.Stop();
        var perRolloutMs = sw.Elapsed.TotalMilliseconds / R;

        // ── Report ──────────────────────────────────────────────────────────
        var rolloutsPer3s = 3000.0 / perRolloutMs;
        _out.WriteLine(
            $"[PERF] clone={perCloneUs:F1}us  rollout={perRolloutMs:F1}ms  => ~{rolloutsPer3s:F0} rollouts / 3s decision");
        _out.WriteLine(
            $"[PERF] board: 2 players × (5 creatures + 5 lands + 3 hand + 20-card library), maxTurns=6");

        // Report-only: wall-clock time depends on the machine and its load, so
        // it is printed, not asserted (#4176). The load-independent guard is
        // AClone_AllocatesWithinItsBudget below.
    }

    /// <summary>
    /// The load-independent guard on clone cost: bytes allocated per clone of
    /// the representative board (managed allocations on this thread, the same
    /// on any machine). Since #4148 a clone also copies each card's behaviour;
    /// the budget is about twice what that costs today on this board, so a
    /// step change fails while ordinary drift does not.
    /// </summary>
    [Fact]
    public void AClone_AllocatesWithinItsBudget()
    {
        var (alice, bob) = BuildRepresentativeMidGameBoard();
        var players = new[] { alice, bob };
        for (var i = 0; i < 20; i++) _ = GameStateCloner.Clone(players);

        const int N = 50;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < N; i++) _ = GameStateCloner.Clone(players);
        var perCloneKb = (GC.GetAllocatedBytesForCurrentThread() - before) / 1024.0 / N;

        _out.WriteLine($"[PERF] clone allocates {perCloneKb:F1} KB");
        perCloneKb.Should().BeLessThan(AllocationBudgetKb, "a clone of this board allocates within its budget");
    }

    private const double AllocationBudgetKb = 300; // 150 KB measured at #4148

    // ── Board builder ────────────────────────────────────────────────────────

    /// <summary>
    /// Builds a representative mid-game board. No spells on the stack and no
    /// abilities wired — the creatures are plain vanilla permanents with mixed
    /// tap/damage/counter state. This keeps RunGameAsync safe with
    /// DeterministicBotAgent (which always passes priority) while being
    /// substantially heavier than an empty board.
    /// </summary>
    private (Player alice, Player bob) BuildRepresentativeMidGameBoard()
    {
        var alice = _game.Alice;
        var bob   = _game.Bob;
        bob.SetLifeTotal(14);   // 14 life = mid-game feel

        alice.GainEnergy(2);
        alice.AddPoisonCounters(1);

        // ── Alice battlefield: 5 creatures + 5 lands ──────────────────────

        // 1. Tapped bear
        var a1 = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        a1.ChangeOwner(alice); a1.ChangeController(alice);
        _game.Place(alice, a1);
        a1.Tap();

        // 2. Untapped creature with 1 damage
        var a2 = new Creature("Hill Giant", "{3}{R}", 3, 3);
        a2.ChangeOwner(alice); a2.ChangeController(alice);
        _game.Place(alice, a2);
        a2.TakeDamage(1);

        // 3. Creature with a +1/+1 counter, no summoning sickness
        var a3 = new Creature("Llanowar Elves", "{G}", 1, 1);
        a3.ChangeOwner(alice); a3.ChangeController(alice);
        _game.Place(alice, a3);
        a3.ClearSummoningSickness();
        a3.Counters.Add(CounterType.PlusOnePlusOne, 1);

        // 4. Fresh untapped creature
        var a4 = new Creature("Craw Wurm", "{4}{G}{G}", 6, 4);
        a4.ChangeOwner(alice); a4.ChangeController(alice);
        _game.Place(alice, a4);

        // 5. Creature with 2 damage + tapped
        var a5 = new Creature("Serra Angel", "{3}{W}{W}", 4, 4);
        a5.ChangeOwner(alice); a5.ChangeController(alice);
        _game.Place(alice, a5);
        a5.TakeDamage(2);
        a5.Tap();

        // Alice lands: 3 tapped + 2 untapped
        AddLands(alice, "Forest",   tapped: true,  count: 3);
        AddLands(alice, "Mountain", tapped: false, count: 2);

        // ── Alice hand + library ───────────────────────────────────────────
        AddHand(alice, "Counterspell",    "{U}{U}");
        AddHand(alice, "Lightning Bolt",  "{R}");
        AddHand(alice, "Giant Growth",    "{G}");
        SeedLibrary(alice, count: 20);

        // ── Bob battlefield: 5 creatures + 5 lands ────────────────────────

        var b1 = new Creature("Goblin Guide", "{R}", 2, 2);
        b1.ChangeOwner(bob); b1.ChangeController(bob);
        _game.Place(bob, b1);
        b1.Tap();

        var b2 = new Creature("Memnite", "{0}", 1, 1);
        b2.ChangeOwner(bob); b2.ChangeController(bob);
        _game.Place(bob, b2);

        var b3 = new Creature("Savannah Lions", "{W}", 2, 1);
        b3.ChangeOwner(bob); b3.ChangeController(bob);
        _game.Place(bob, b3);
        b3.ClearSummoningSickness();
        b3.Counters.Add(CounterType.PlusOnePlusOne, 2);

        var b4 = new Creature("Shivan Dragon", "{4}{R}{R}", 5, 5);
        b4.ChangeOwner(bob); b4.ChangeController(bob);
        _game.Place(bob, b4);
        b4.TakeDamage(3);

        var b5 = new Creature("Stone Golem", "{5}", 4, 4);
        b5.ChangeOwner(bob); b5.ChangeController(bob);
        _game.Place(bob, b5);

        // Bob lands: 2 tapped + 3 untapped
        AddLands(bob, "Mountain", tapped: true,  count: 2);
        AddLands(bob, "Plains",   tapped: false, count: 3);

        // ── Bob hand + library ─────────────────────────────────────────────
        AddHand(bob, "Swords to Plowshares", "{W}");
        AddHand(bob, "Terror",               "{1}{B}");
        AddHand(bob, "Shock",                "{R}");
        SeedLibrary(bob, count: 20);

        return (alice, bob);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private void AddLands(Player owner, string name, bool tapped, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var land = new Land(name);
            land.ChangeOwner(owner);
            land.ChangeController(owner);
            _game.Place(owner, land);
            if (tapped) land.Tap();
        }
    }

    private void AddHand(Player owner, string name, string cost)
    {
        var card = new Instant(name, cost);
        card.ChangeOwner(owner);
        _game.Place(owner, card, ZoneType.Hand);
    }

    private void SeedLibrary(Player player, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var land = new Land("Forest");
            land.ChangeOwner(player);
            _game.Place(player, land, ZoneType.Library);
        }
    }

    private static void RunOneRollout(IReadOnlyList<Player> players, int seed)
    {
        var sb = SandboxGame.From(players, new GameRandom(seed), _ => new DeterministicBotAgent());
        sb.Driver.RunGameAsync(maxTurns: 6, startingPlayerIndex: 0, System.Threading.CancellationToken.None)
          .GetAwaiter().GetResult();
    }
}
