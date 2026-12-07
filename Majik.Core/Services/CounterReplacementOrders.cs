using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.Services;

/// <summary>
/// CR 616.1 — the player affected by a counter placement (the permanent's
/// controller, or the player getting the counters) orders the replacements
/// that apply to it. The one rule for which orders differ, which is best for
/// that player and when they are asked, for every way counters are put: the
/// counters a permanent enters with (<see cref="EntryCounters"/>), counters put
/// on a permanent (<see cref="CountersService"/>) and on a player
/// (<see cref="PlayerCountersService"/>).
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

    /// <summary>Apply the replacements in the order
    /// <paramref name="affected"/> chooses (<see cref="ReplacementBus.OrderChooser"/>);
    /// they are asked only when the order changes the number. Null when the
    /// placement was cancelled.</summary>
    internal static TIntent? ApplyChosen<TIntent>(
        ReplacementBus bus, TIntent add, CounterType type, Player? affected,
        Func<ReplacementOrder<TIntent>, string> describe)
        where TIntent : class, ICounterPlacementIntent<TIntent>
    {
        var options = Distinct(bus, add, type);
        var pick = options.Count > 1 && affected is not null && bus.OrderChooser is { } choose
            ? choose(affected, options.Select(describe).ToList())
            : 0;
        if (pick < 0 || pick >= options.Count) pick = 0;
        return bus.ApplyInOrder(add, options[pick].Effects);
    }

    /// <summary>One order as the player reads it: the sources in order, then
    /// what happens, worded by <paramref name="outcome"/> from the number of
    /// counters and their kind.</summary>
    internal static string Describe<TIntent>(
        ReplacementOrder<TIntent> order, TIntent add, Func<int, string, string> outcome)
        where TIntent : class, ICounterPlacementIntent<TIntent>
    {
        var names = string.Join(", then ", order.Effects.Select(e => SourceName(e)));
        var result = order.Result ?? add;
        return $"{names}: {outcome(order.Result?.Amount ?? 0, result.Type.Name)}";
    }

    // Every counter replacement is a CounterAmountReplacement, which names its
    // source (guarded); anything else is a test's own effect.
    private static string SourceName(object effect) => effect switch
    {
        IReplacementSource { Source: { } source } => source.Name,
        _ => effect.GetType().Name,
    };
}
