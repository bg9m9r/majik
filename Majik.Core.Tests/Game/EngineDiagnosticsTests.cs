using FluentAssertions;
using Majik.Core.Game;
using Xunit;

namespace Majik.Core.Tests.Game;

/// <summary>
/// #5023 — <see cref="EngineDiagnostics.Collect"/> holds the faults of the
/// games its caller runs, never those of a game run on another flow.
/// </summary>
public sealed class EngineDiagnosticsTests
{
    private static void Report(string context) =>
        EngineDiagnostics.Report(new InvalidOperationException("zz"), context);

    private static IEnumerable<string> Contexts(FaultCollector collector) =>
        collector.Faults.Select(f => f.Context);

    [Fact]
    public async Task TwoFlowsRunningAtOnce_EachCollectOnlyTheirOwn()
    {
        var aIsCollecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bIsCollecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<string[]> Flow(string name, TaskCompletionSource mine, TaskCompletionSource other)
        {
            using var faults = EngineDiagnostics.Collect();
            mine.SetResult();
            await other.Task;
            await Task.Run(() => Report(name));
            return Contexts(faults).ToArray();
        }

        var seen = await Task.WhenAll(
            Flow("a", aIsCollecting, bIsCollecting),
            Flow("b", bIsCollecting, aIsCollecting));

        seen[0].Should().Equal("a");
        seen[1].Should().Equal("b");
    }

    [Fact]
    public async Task AFaultOfAGameTheCallerStarted_IsCollected_AcrossItsAwaits()
    {
        using var faults = EngineDiagnostics.Collect();

        await Task.Run(async () =>
        {
            await Task.Yield();
            Report("on the engine task");
        });

        faults.Faults.Should().ContainSingle()
            .Which.ToString().Should().Be("on the engine task: InvalidOperationException: zz");
    }

    [Fact]
    public void Collectors_Nest_AndADisposedOneCollectsNoMore()
    {
        using var outer = EngineDiagnostics.Collect();
        var inner = EngineDiagnostics.Collect();
        Report("both");
        inner.Dispose();
        Report("outer only");

        Contexts(inner).Should().Equal("both");
        Contexts(outer).Should().Equal("both", "outer only");
    }

    [Fact]
    public async Task ADisposedCollector_StaysClosed_ForAFlowThatStillHoldsIt()
    {
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var collector = EngineDiagnostics.Collect();
        var late = Task.Run(async () =>
        {
            await go.Task;
            Report("late");
        });
        collector.Dispose();
        go.SetResult();
        await late;

        collector.Faults.Should().BeEmpty();
    }
}
