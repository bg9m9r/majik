using Majik.Core.Events;
using Majik.Core.Layers;
using Majik.Core.Layers.Legacy;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// #4586 — the ceiling on what dependency (CR 613.8) costs on the boards of the
/// full-game gate. <see cref="LayerEngine"/> finds a dependency by trying one
/// part before another on a copy of the rows, which is quadratic in the parts
/// of one sublayer when every part reads what the others change (plan, step 6,
/// risks). This test plays a sample of the gate's games, computes the view at
/// the start of every step, and fails when one <c>Compute</c> asks about more
/// pairs of parts than <see cref="PairsPerCompute"/>. A trial application
/// answers one pair, so the same number bounds the trial applications.
///
/// <para>Today almost no pair needs a trial: the legacy adapter's parts read no
/// row of the view, so nothing another part does can change them, and a part is
/// not tried where its layer cannot change what the other reads (two anthems).
/// As steps 6.6 to 6.9 port effect classes to data, more of the pairs asked will be tried;
/// the ceiling is on the pairs so that a port does not have to move it. It is a
/// guard against a change that makes the engine ask far more (the order worked
/// out from every pair instead of from the first part that waits for none),
/// not a budget to spend. The opt-in <see cref="LayerEngineTimingTests"/>
/// reports the distribution.</para>
/// </summary>
[Trait("Category", "FullGameGate")]
[Collection(HandlerHookCollection.Name)]
[Trait("Category", "Guard")]
public sealed class LayerDependencyCeilingTests
{
    /// <summary>The most pairs of parts one <c>Compute</c> may ask about on a gate board, and
    /// so the most trial applications. Measured on 2026-12-08 over the 16,771 boards of 125
    /// gate games: at most 91 pairs (mean 2.9, 95th percentile 21) and at most 1 trial
    /// application (8 in all).</summary>
    public const int PairsPerCompute = 128;

    private const int Games = 25;
    private const int MaxTurns = 30;
    private static readonly TimeSpan GameTimeout = TimeSpan.FromSeconds(120);
    private readonly ITestOutputHelper _out;
    public LayerDependencyCeilingTests(ITestOutputHelper output) => _out = output;

    [Fact]
    [ExpectsContainedFault]
    public async Task OnTheGatesBoards_OneComputeAsksAboutFewPairs_AndTriesNoMore()
    {
        var all = FullGameGateTests.AllGames();
        var stride = Math.Max(1, all.Count / Games);
        var games = all.Where((_, i) => i % stride == stride / 2).Take(Games).ToList();

        var boards = 0;
        long pairs = 0, trials = 0, dependencies = 0;
        int most = 0, mostTrials = 0;
        var worst = "none";
        var failures = new List<string>();

        void Probe(Majik.Core.Game.Game game, GateGame played)
        {
            try
            {
                var capture = LegacyBoard.Capture(game);
                LayerEngine.Compute(capture.Board, capture.Effects, out var work);
                boards++;
                pairs += work.Pairs;
                trials += work.TrialApplications;
                dependencies += work.Dependencies;
                if (work.TrialApplications > work.Pairs) failures.Add($"more trial applications than pairs: {work}");
                mostTrials = Math.Max(mostTrials, work.TrialApplications);
                if (work.Pairs <= most) return;
                most = work.Pairs;
                worst = $"{played}: {work}";
            }
            catch (Exception ex)
            {
                // An event handler must not throw (the facade's fail-fast sink): record it.
                failures.Add($"{ex.GetType().Name}: {ex.Message} @ {FullGameGateRunner.TopEngineFrame(ex)}");
            }
        }

        using (FullGameGateRunner.CaptureHandlerFaults())
        {
            foreach (var game in games)
            {
                await FullGameGateRunner.RunAsync(game, MaxTurns, GameTimeout,
                    facade => facade.EventBus.Subscribe<StepStartedEvent>(_ => Probe(facade.Alice.Game!, game)));
            }
        }

        _out.WriteLine($"LAYER DEPENDENCY games={games.Count} boards={boards} pairs={pairs} trials={trials} dependencies={dependencies} "
                       + $"most trials in one Compute={mostTrials}, most pairs={most} ({worst})");
        Assert.True(failures.Count == 0, "boards failed to compute:\n" + string.Join("\n", failures.Distinct().Take(10)));
        Assert.True(boards > 1000, $"only {boards} boards were computed: the sample no longer says anything");
        Assert.True(most <= PairsPerCompute,
            $"One Compute asked about {most} pairs of parts (ceiling {PairsPerCompute}) on {worst}. "
            + "Find what made the engine ask more (CR 613.8) before raising the ceiling.");
    }
}
