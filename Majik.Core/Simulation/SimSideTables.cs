using System.Collections.Concurrent;
using Majik.Core.Abilities;
using Majik.Core.Keywords;

namespace Majik.Core.Simulation;

/// <summary>
/// #4148 — process-wide side tables keyed by a behaviour object (an ability,
/// a cost delegate). The rebinder gives a simulated copy its own copy of such
/// an object, and a table keyed by reference would not know the copy: a
/// prowess trigger would stop pumping, a mana ability's declared life cost
/// would vanish from the payment planner. Each such table is listed here with
/// how its entry is carried to the copy (the value rebound too, so a service
/// in it is the copy's own). <c>ProcessWideTablesHoldNoGameTests</c> fails on
/// a table keyed by a type the rebinder copies that is not listed here.
/// </summary>
internal static class SimSideTables
{
    /// <summary>Key type → carry the entry of <c>original</c> (if any) to <c>copy</c>.</summary>
    internal static readonly (Type Key, Action<object, object, SimRebinder> Carry)[] Tables =
    [
        (typeof(Action<Majik.Core.Players.Player>), (o, c, _) => ManaAbilityCosts.CarryOver((Action<Majik.Core.Players.Player>)o, (Action<Majik.Core.Players.Player>)c)),
        (typeof(TriggeredAbility), (o, c, r) => ProwessFactory.CarryOver((TriggeredAbility)o, (TriggeredAbility)c, r)),
    ];

    private static readonly ConcurrentDictionary<Type, Action<object, object, SimRebinder>[]> ForType = new();

    /// <summary>The carries for an object of runtime type <paramref name="t"/>; empty for most types.</summary>
    internal static Action<object, object, SimRebinder>[] For(Type t) =>
        ForType.GetOrAdd(t, static t => Tables.Where(x => x.Key.IsAssignableFrom(t)).Select(x => x.Carry).ToArray());
}
