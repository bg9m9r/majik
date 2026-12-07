using Majik.Core.Counters;
using Majik.Core.Effects;

namespace Majik.Core.Services;

/// <summary>
/// CR 616.1 — the player affected by a counter placement (the permanent's
/// controller, or the player getting the counters) orders the replacements
/// that apply to it. The one rule for which orders differ and which is best
/// for that player, for every way counters are put: the counters a permanent
/// enters with (<see cref="EntryCounters"/>), counters put on a permanent
/// (<see cref="CountersService"/>) and on a player
/// (<see cref="PlayerCountersService"/>). Only the entry path can ask; the
/// others take the best order.
/// </summary>
internal static class CounterReplacementOrders
{
    /// <summary>Kinds of counters the affected player wants fewer of.</summary>
    private static bool Unwanted(CounterType type) =>
        type == CounterType.MinusOneMinusOne
        || type == CounterType.MinusZeroMinusOne
        || type == CounterType.Stun
        || type == CounterType.Poison;

    /// <summary>One order per distinct number of counters, best for the
    /// affected player first: the most counters, or the fewest unwanted ones.
    /// A single entry when the order does not matter.</summary>
    internal static IReadOnlyList<ReplacementOrder<TIntent>> Distinct<TIntent>(
        ReplacementBus bus, TIntent add, CounterType type)
        where TIntent : class, ICounterPlacementIntent<TIntent>
    {
        var unwanted = Unwanted(type);
        return bus.Orders(add)
            .GroupBy(o => o.Result?.Amount ?? 0)
            .OrderBy(g => unwanted ? g.Key : -g.Key)
            .Select(g => g.First())
            .ToList();
    }

    /// <summary>Apply the replacements in the order best for the affected
    /// player; null when the placement was cancelled.</summary>
    internal static TIntent? ApplyBest<TIntent>(ReplacementBus bus, TIntent add, CounterType type)
        where TIntent : class, ICounterPlacementIntent<TIntent> =>
        bus.ApplyInOrder(add, Distinct(bus, add, type)[0].Effects);
}
