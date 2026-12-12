using Majik.Core.Events;

namespace Majik.Core.Abilities;

internal enum ZoneTriggerTiming
{
    Ordinary,
    LookBack,
    Arrival,
    Inapplicable,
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

    internal ZoneTriggerTiming ZoneTiming => DefaultTiming(EventType);

    internal static ZoneTriggerTiming DefaultTiming(Type eventType)
    {
        if (typeof(CardMovedEvent).IsAssignableFrom(eventType) || typeof(PermanentSacrificedEvent).IsAssignableFrom(eventType))
            throw new InvalidOperationException("A zone-change condition requires an explicit timing builder (CR 603.10a).");
        return ZoneTriggerTiming.Ordinary;
    }

    internal ZoneTriggerTiming TimingFor(GameEvent e) => ZoneTiming;

    /// <summary>
    /// True iff the event causes the ability to fire.
    /// </summary>
    bool Matches(GameEvent e, ITriggeredAbility ability);
}

/// <summary>An inherent rules trigger whose firing can be rebound to a game copy,
/// including while it is waiting for the stack.</summary>
internal interface ICopiableRulesTrigger : ITriggerCondition;

/// <summary>A trigger that records an actual firing. A legality query must leave
/// that record alone, and reversing the action must undo it (CR 732.1).</summary>
internal interface IRecordsTriggerFiring : ITriggerCondition
{
    void Queued(ITriggeredAbility firing);
    void Withdrawn(ITriggeredAbility firing);
}
