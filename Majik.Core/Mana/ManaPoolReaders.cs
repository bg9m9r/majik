namespace Majik.Core.Mana;

internal readonly record struct ManaComparison(int Left, int Right, int? Threshold);
internal sealed record ManaReadSnapshot(long BoardRevision, ManaComparison[] Values)
{
    // Both operands are sums of unspent units. Between identical events, they can
    // only increase. Their difference drifts by slope every deterministic cycle.
    // The opposite operand bounds any excursion between two samples of the event.
    internal long? CyclesUntilStable(ManaReadSnapshot previous)
    {
        if (BoardRevision != previous.BoardRevision || Values.Length != previous.Values.Length) return null;
        long cycles = 0;
        for (var i = 0; i < Values.Length; i++)
        {
            var (left, right, limit) = Values[i];
            if (limit is not int threshold) continue;
            long dl = left - previous.Values[i].Left, dr = right - previous.Values[i].Right;
            if (dl < 0 || dr < 0) return null;
            if (((long)previous.Values[i].Left - previous.Values[i].Right < threshold) != ((long)left - right < threshold))
                return null; // Start the proof again with the changed comparison.
            var slope = dl - dr;
            var difference = (long)left - right;
            if (slope > 0)
                cycles = Math.Max(cycles, Ceiling(threshold + dr - difference, slope));
            if (slope < 0)
                cycles = Math.Max(cycles, Ceiling(difference + dl - threshold + 1, -slope));
        }
        return cycles;
    }

    private static long Ceiling(long amount, long step) => amount <= 0 ? 0 : 1 + (amount - 1) / step;
}
