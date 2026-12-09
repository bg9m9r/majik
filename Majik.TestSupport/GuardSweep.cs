namespace Majik.TestSupport;

/// <summary>
/// A guard that plays or binds every card of the pool does one independent job
/// for each card. Run in a loop it is a single chain of thousands of jobs, the
/// longest in <c>tools/test-slot.sh --guards</c> (#5245); run here, the jobs of
/// one class spread over the machine's threads, and what comes out is the same
/// list in the same order. A job builds its own game, which shares nothing
/// with another's (state lives on the game; <c>ProcessWideStateInventoryTests</c>).
/// </summary>
public static class GuardSweep
{
    /// <summary>How many jobs of one sweep run at a time: a few, since the
    /// other guard classes run beside it.</summary>
    public static readonly int Degree = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    /// <summary>The results of <paramref name="job"/> over <paramref name="items"/>,
    /// in the order of <paramref name="items"/>.</summary>
    public static async Task<IReadOnlyList<TResult>> SelectAsync<T, TResult>(
        IEnumerable<T> items, Func<T, Task<TResult>> job)
    {
        var list = items.ToList();
        var results = new TResult[list.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, list.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Degree },
            async (index, _) => results[index] = await job(list[index]));
        return results;
    }
}
