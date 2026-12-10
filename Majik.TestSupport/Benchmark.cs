using System.Diagnostics;

namespace Majik.TestSupport;

/// <summary>
/// #5136 — a performance check that cannot fail a normal run: the work and its
/// assertions always happen, and the time limit holds only when
/// <c>MAJIK_BENCHMARKS=1</c> (filter <c>Category=Benchmark</c>). A loaded
/// runner says nothing about the code, so no test of the suite asserts how long
/// something took.
/// </summary>
public static class Benchmark
{
    public const string Variable = "MAJIK_BENCHMARKS";

    public static bool Enabled => Environment.GetEnvironmentVariable(Variable) == "1";

    /// <summary>Run <paramref name="work"/> once; when benchmarks are on, run
    /// it three times and fail unless the best run is under
    /// <paramref name="limit"/>.</summary>
    public static void Within(TimeSpan limit, Action work, Action<TimeSpan>? measured = null)
    {
        var best = TimeSpan.MaxValue;
        for (var run = 0; run < (Enabled ? 3 : 1); run++)
        {
            var watch = Stopwatch.StartNew();
            work();
            watch.Stop();
            measured?.Invoke(watch.Elapsed);
            if (watch.Elapsed < best) best = watch.Elapsed;
        }

        if (Enabled && best >= limit)
        {
            throw new InvalidOperationException(
                $"Benchmark: the best of three runs took {best.TotalMilliseconds:0} ms; the limit is {limit.TotalMilliseconds:0} ms.");
        }
    }

    /// <summary>Run <paramref name="work"/> exactly once (for work that cannot
    /// repeat, such as a game that is played out); the limit holds only when
    /// benchmarks are on.</summary>
    public static void Once(TimeSpan limit, Action work) =>
        OnceAsync(limit, () => { work(); return Task.CompletedTask; }).GetAwaiter().GetResult();

    /// <summary>The asynchronous <see cref="Once"/>.</summary>
    public static async Task OnceAsync(TimeSpan limit, Func<Task> work)
    {
        var watch = Stopwatch.StartNew();
        await work();
        if (Enabled && watch.Elapsed >= limit)
        {
            throw new InvalidOperationException(
                $"Benchmark: the run took {watch.Elapsed.TotalMilliseconds:0} ms; the limit is {limit.TotalMilliseconds:0} ms.");
        }
    }
}
