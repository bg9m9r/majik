using Majik.Core.Events;

namespace Majik.Core.Abilities;

internal enum ZoneTriggerTiming
{
    Ordinary,
    LookBack,
    Arrival,
}

/// <summary>
/// Predicate that decides whether a game event causes a triggered ability to fire.
/// </summary>
public interface ITriggerCondition
{
    /// <summary>
    /// Concrete event type this condition cares about. Used by TriggerManager to
    /// subscribe selectively and short-circuit non-matching events.
    /// </summary>
    Type EventType { get; }

    internal ZoneTriggerTiming ZoneTiming => ZoneTriggerTiming.Ordinary;

    internal ZoneTriggerTiming TimingFor(GameEvent e) => ZoneTiming;

    /// <summary>
    /// True iff the event causes the ability to fire.
    /// </summary>
    bool Matches(GameEvent e, ITriggeredAbility ability);
}
