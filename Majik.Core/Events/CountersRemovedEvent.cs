using Majik.Core.Cards;
using Majik.Core.Counters;

namespace Majik.Core.Events;

/// <summary>
/// CR 122.1, 603.2c — counters of one kind were removed from a permanent, published once by
/// <see cref="Services.CountersService"/> for each removal that took any. A zone change is not a
/// removal (CR 122.2): the new object has none.
/// </summary>
internal sealed class CountersRemovedEvent(Permanent target, CounterType type, int amount, int remaining) : GameEvent
{
    public Permanent Target { get; } = target;
    public CounterType CounterType { get; } = type;
    public int Amount { get; } = amount;

    /// <summary>How many of the kind are left.</summary>
    public int Remaining { get; } = remaining;
}
